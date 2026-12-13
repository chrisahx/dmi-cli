"""Offline installer tests. Optionally exercise real release archives via DMI_TEST_RELEASE_DIR."""
import hashlib
import io
import os
from pathlib import Path
import platform
import shutil
import subprocess
import tarfile
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
TAG = "v1.2.3"
FAKE = b"""#!/usr/bin/env bash
case "$1" in
  --version) echo 1.2.3 ;;
  --help) echo history ;;
  *) exit 99 ;;
esac
"""


class InstallerTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.assets = self.root / "assets"
        self.assets.mkdir()
        self.tools = self.root / "tools"
        self.tools.mkdir()
        self.home = self.root / "home"
        self.home.mkdir()
        self.bin = self.home / "custom bin"
        self.env = {k: v for k, v in os.environ.items() if not k.startswith(("DMI_", "DOTNET_"))}
        self.env.update(HOME=str(self.home), PATH=str(self.tools) + os.pathsep + os.environ["PATH"],
                        FIXTURE_ASSETS=str(self.assets), FIXTURE_TAG=TAG,
                        FIXTURE_OS="Linux", FIXTURE_ARCH="x86_64")
        self.script("uname", """#!/usr/bin/env bash
case "$1" in
  -s) echo "$FIXTURE_OS" ;;
  -m) echo "$FIXTURE_ARCH" ;;
  *) exit 1 ;;
esac
""")
        self.script("curl", """#!/usr/bin/env bash
set -euo pipefail
out=
url=
while (($#)); do
  case "$1" in
    --output) out="$2"; shift 2 ;;
    --write-out) shift 2 ;;
    https://*) url="$1"; shift ;;
    *) shift ;;
  esac
done
expected_repository="${DMI_REPOSITORY_URL:-https://github.com/chrisahx/dmi-cli}"
[[ "$url" == "${expected_repository%/}/releases/"* ]] || {
  echo "Unexpected release URL: $url" >&2
  exit 1
}
if [[ "$url" == */releases/latest ]]; then
  printf '%s' "https://github.com/chrisahx/dmi-cli/releases/tag/$FIXTURE_TAG"
else
  cp "$FIXTURE_ASSETS/${url##*/}" "$out"
fi
""")

    def script(self, name, content):
        path = self.tools / name
        path.write_text(content, encoding="utf-8")
        path.chmod(0o755)
        return path

    def archive(self, rid="linux-x64", entries=None, tag=TAG):
        asset = self.assets / f"dmi-{tag}-{rid}.tar.gz"
        if entries is None:
            entries = [("dmi", FAKE), ("LICENSE", b"MIT fixture"), ("THIRD-PARTY-NOTICES.txt", b"fixture notices")]
        with tarfile.open(asset, "w:gz") as archive:
            for name, value in entries:
                member = tarfile.TarInfo(name)
                member.mode = 0o755 if name == "dmi" else 0o644
                if isinstance(value, tarfile.TarInfo):
                    archive.addfile(value)
                else:
                    member.size = len(value)
                    archive.addfile(member, io.BytesIO(value))
        digest = hashlib.sha256(asset.read_bytes()).hexdigest()
        (self.assets / "SHA256SUMS").write_text(f"{digest}  {asset.name}\n", encoding="ascii")
        return asset

    def install(self, *args, success=True):
        result = subprocess.run(["bash", str(ROOT / "install.sh"), *args],
                                env=self.env, cwd=self.root, capture_output=True, text=True, timeout=90)
        if success:
            self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        else:
            self.assertNotEqual(0, result.returncode, result.stdout)
        return result

    def existing_install(self):
        self.bin.mkdir()
        old = self.bin / "dmi"
        old.write_text("old executable", encoding="utf-8")
        return old

    def test_latest_install_and_pinned_update(self):
        self.archive()
        self.install("--install-dir", str(self.bin))
        command = self.bin / "dmi"
        self.assertTrue(command.is_symlink())
        first = command.resolve()
        self.assertEqual("1.2.3", subprocess.check_output([str(command), "--version"], text=True).strip())
        self.install("--version", TAG, "--install-dir", str(self.bin))
        self.assertNotEqual(first, command.resolve())
        self.assertTrue(first.exists(), "Keep old bundles for running processes")
        self.assertIn("Add this directory to your PATH", self.install("--version", TAG, "--install-dir", str(self.bin)).stdout)

    def test_default_install_directory(self):
        self.archive()
        self.install()
        self.assertTrue((self.home / ".local/bin/dmi").is_symlink())

    def test_platform_selection(self):
        for os_name, rid_os in (("Linux", "linux"), ("Darwin", "osx")):
            for arch, rid_arch in (("amd64", "x64"), ("aarch64", "arm64")):
                with self.subTest(os=os_name, arch=arch):
                    self.env.update(FIXTURE_OS=os_name, FIXTURE_ARCH=arch)
                    self.archive(f"{rid_os}-{rid_arch}")
                    self.install("--install-dir", str(self.bin))

    def test_unsupported_platform(self):
        for name, value in (("FIXTURE_OS", "Windows_NT"), ("FIXTURE_ARCH", "riscv64")):
            with self.subTest(name=name):
                original = self.env[name]
                self.env[name] = value
                self.install(success=False)
                self.env[name] = original

    def test_checksum_mismatch_preserves_old_command(self):
        asset = self.archive()
        old = self.existing_install()
        asset.write_bytes(asset.read_bytes() + b"corruption")
        self.install("--install-dir", str(self.bin), success=False)
        self.assertEqual("old executable", old.read_text())

    def test_missing_and_duplicate_checksums_are_rejected(self):
        asset = self.archive()
        checksums = self.assets / "SHA256SUMS"
        line = checksums.read_text()
        for content in ("", line + line, f"invalid  {asset.name}\n"):
            with self.subTest(content=content):
                checksums.write_text(content)
                self.install(success=False)

    def test_unsafe_archives_are_rejected(self):
        symlink = tarfile.TarInfo("dmi")
        symlink.type = tarfile.SYMTYPE
        symlink.linkname = "/bin/sh"
        hardlink = tarfile.TarInfo("dmi")
        hardlink.type = tarfile.LNKTYPE
        hardlink.linkname = "THIRD-PARTY-NOTICES.txt"
        invalid = [
            [("../escaped", FAKE)],
            [("/tmp/escaped", FAKE)],
            [("dmi", FAKE), ("dmi", FAKE)],
            [("dmi", symlink)],
            [("dmi", hardlink)],
            [("dmi", FAKE), ("unexpected.dll", b"extra")],
            [("THIRD-PARTY-NOTICES.txt", b"missing executable")],
        ]
        for entries in invalid:
            with self.subTest(entries=[name for name, _ in entries]):
                self.archive(entries=entries)
                self.install(success=False)
        self.assertFalse((self.root / "escaped").exists())

    def test_failed_executable_check_preserves_existing_symlink(self):
        self.archive()
        self.install("--install-dir", str(self.bin))
        previous = (self.bin / "dmi").resolve()
        for contents in (b"#!/usr/bin/env bash\nexit 1\n",
                         FAKE.replace(b"1.2.3", b"9.9.9")):
            self.archive(entries=[("dmi", contents), ("LICENSE", b"MIT fixture"), ("THIRD-PARTY-NOTICES.txt", b"notices")])
            self.install("--install-dir", str(self.bin), success=False)
            self.assertEqual(previous, (self.bin / "dmi").resolve())
            self.assertTrue(previous.exists())

    def test_symlink_bundle_directory_is_rejected(self):
        self.archive()
        self.bin.mkdir()
        (self.bin / ".dmi-bundles").symlink_to(self.assets, target_is_directory=True)
        self.install("--install-dir", str(self.bin), success=False)

    def test_shasum_fallback(self):
        if not shutil.which("shasum"):
            self.skipTest("shasum is not available on this test host")
        self.archive()
        isolated = self.root / "isolated-tools"
        isolated.mkdir()
        for tool in ("bash", "tar", "mktemp", "chmod", "mv", "mkdir", "ln", "rm", "rmdir", "cp", "shasum", "gzip"):
            (isolated / tool).symlink_to(shutil.which(tool))
        for tool in ("uname", "curl"):
            (isolated / tool).symlink_to(self.tools / tool)
        self.env["PATH"] = str(isolated)
        self.install("--install-dir", str(self.bin))
        self.assertTrue((self.bin / "dmi").is_symlink())

    def test_latest_must_be_a_cli_release(self):
        self.env["FIXTURE_TAG"] = "core-v1.2.3"
        self.install(success=False)
        self.assertFalse((self.home / ".local/bin/dmi").exists())

    def test_invalid_options_and_tags(self):
        for args in (("--version",), ("--install-dir",), ("--unknown",),
                     ("--version", "core-v1.2.3"), ("--version", "../other"),
                     ("--version", "v01.2.3"), ("--version", "v1.2.3-01"),
                     ("--version", "v1.2.3-rc..1")):
            self.install(*args, success=False)

    @unittest.skipUnless(os.environ.get("DMI_TEST_RELEASE_DIR"), "Set DMI_TEST_RELEASE_DIR to test real archives")
    def test_real_release_install_update_and_locations(self):
        release = Path(os.environ["DMI_TEST_RELEASE_DIR"]).resolve()
        tag = os.environ.get("DMI_TEST_RELEASE_TAG", "v0.1.0-smoke")
        rid_os = "osx" if platform.system() == "Darwin" else "linux"
        rid_arch = "arm64" if platform.machine() in ("aarch64", "arm64") else "x64"
        asset = f"dmi-{tag}-{rid_os}-{rid_arch}.tar.gz"
        for name in (asset, "SHA256SUMS"):
            shutil.copyfile(release / name, self.assets / name)
        self.env.update(FIXTURE_TAG=tag, FIXTURE_OS=platform.system(), FIXTURE_ARCH=platform.machine())
        self.install("--version", tag, "--install-dir", str(self.bin))
        self.install("--install-dir", str(self.bin))
        subprocess.run(["python3", str(ROOT / "scripts/release.py"), "smoke", str(self.bin / "dmi"),
                        "--version", tag[1:]], check=True, timeout=90)
        self.assertFalse((self.home / ".config/dmi/config.json").exists(),
                         "Installer itself must not touch location configuration")


if __name__ == "__main__":
    unittest.main()
