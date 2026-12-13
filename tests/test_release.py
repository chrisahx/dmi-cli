import importlib.util
from pathlib import Path
import tempfile
import argparse
import tarfile
import zipfile
from unittest.mock import patch
import unittest
import xml.etree.ElementTree as ET

spec = importlib.util.spec_from_file_location("release", Path(__file__).resolve().parents[1] / "scripts/release.py")
release = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release)


class ReleaseTests(unittest.TestCase):
    def test_standalone_publish_profile_is_available_in_checkout(self):
        profile = release.ROOT / "src/DMI.Cli/Properties/PublishProfiles/Standalone.pubxml"
        self.assertTrue(profile.is_file(), "The standalone publish profile must be committed, not ignored.")
        properties = ET.parse(profile).getroot().find("PropertyGroup")
        for name in ("SelfContained", "PublishSingleFile", "IncludeNativeLibrariesForSelfExtract"):
            with self.subTest(property=name):
                self.assertEqual("true", properties.findtext(name))
        for name in ("PublishTrimmed", "PublishAot"):
            with self.subTest(property=name):
                self.assertEqual("false", properties.findtext(name))

    def test_separate_cli_and_core_tag_namespaces(self):
        self.assertEqual("1.2.3", release.release_version("v1.2.3"))
        self.assertEqual("1.2.3-rc.1", release.release_version("core-v1.2.3-rc.1", "core"))
        for tag in ("core-v1.2.3", "v01.2.3", "v1.2", "v1.2.3-01", "v1.2.3-rc..1", "v1.2.3/path"):
            with self.subTest(tag=tag), self.assertRaises(ValueError):
                release.release_version(tag)

    def test_cli_release_requires_exactly_six_named_archives(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)
            for rid in release.RIDS:
                (path / (f"dmi-v1.2.3-{rid}" + (".zip" if rid.startswith("win-") else ".tar.gz"))).write_bytes(b"fixture")
            release.verify_cli_assets(path, "v1.2.3")
            (path / "unexpected.zip").write_bytes(b"no")
            with self.assertRaises(ValueError):
                release.verify_cli_assets(path, "v1.2.3")
            (path / "unexpected.zip").unlink()
            (path / "dmi-v1.2.3-win-arm64.zip").unlink()
            with self.assertRaises(ValueError):
                release.verify_cli_assets(path, "v1.2.3")

    def test_archives_have_only_executable_license_and_notices(self):
        for rid in ("linux-x64", "win-x64"):
            with self.subTest(rid=rid), tempfile.TemporaryDirectory() as directory:
                path = Path(directory)
                publish = path / "publish"
                publish.mkdir()
                executable = "dmi.exe" if rid.startswith("win-") else "dmi"
                (publish / executable).write_bytes(b"fixture")
                args = argparse.Namespace(tag="v1.2.3", rid=rid, publish=publish,
                                          output=path / "release", assets=path / "unused")
                with patch.object(release, "third_party_notices", return_value="fixture notices"):
                    release.package_cli(args)
                archive = next(args.output.iterdir())
                if rid.startswith("win-"):
                    with zipfile.ZipFile(archive) as bundle:
                        names = bundle.namelist()
                else:
                    with tarfile.open(archive) as bundle:
                        self.assertTrue(all(member.isfile() for member in bundle.getmembers()))
                        names = bundle.getnames()
                self.assertEqual({executable, "LICENSE", "THIRD-PARTY-NOTICES.txt"}, set(names))

    def test_undeclared_publish_sidecars_are_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)
            (path / "dmi").write_bytes(b"fixture")
            (path / "runtime.dll").write_bytes(b"unexpected dependency")
            args = argparse.Namespace(tag="v1.2.3", rid="linux-x64", publish=path,
                                      output=path / "release", assets=path / "unused")
            with self.assertRaisesRegex(ValueError, "sidecars"):
                release.package_cli(args)

    def test_checksum_file_contains_only_artifacts(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)
            (path / "dmi.tar.gz").write_bytes(b"fixture")
            (path / "unrelated.txt").write_text("not shipped")
            release.checksums(path)
            line = (path / "SHA256SUMS").read_text()
            self.assertTrue(line.endswith("  dmi.tar.gz\n"))
            self.assertNotIn("unrelated", line)


if __name__ == "__main__":
    unittest.main()
