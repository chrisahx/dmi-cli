#!/usr/bin/env python3
"""Shared release validation, archiving, and credential-free executable smoke checks."""
# Release/installer tooling adapted from chrisahx/monta-cli (MIT; see THIRD-PARTY-NOTICES.md).
import argparse
import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
RIDS = ("linux-x64", "linux-arm64", "osx-x64", "osx-arm64", "win-x64", "win-arm64")
VERSION = r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?"


def release_version(tag, component="cli"):
    prefix = "core-v" if component == "core" else "v"
    match = re.fullmatch(re.escape(prefix) + VERSION, tag)
    if not match:
        raise ValueError(f"Expected {prefix}MAJOR.MINOR.PATCH with an optional SemVer prerelease.")
    for identifier in (match.group(4) or "").split("."):
        if identifier.isdigit() and len(identifier) > 1 and identifier.startswith("0"):
            raise ValueError("Numeric prerelease identifiers must not have leading zeroes.")
    return tag[len(prefix):]


def third_party_notices(assets_path, rid):
    """Include supplied license/notice texts verbatim, plus a dependency license index."""
    assets = json.loads(assets_path.read_text(encoding="utf-8"))
    folders = [Path(p) for p in assets["packageFolders"]]
    packages = {name.lower(): data["path"] for name, data in assets["libraries"].items()
                if data["type"] == "package"}
    for framework in assets["project"]["frameworks"].values():
        for dep in framework.get("downloadDependencies", []):
            if dep["name"].lower() == f"microsoft.netcore.app.runtime.{rid}":
                version = dep["version"].strip("[]").split(",")[0].strip()
                packages[f'{dep["name"].lower()}/{version}'] = f'{dep["name"].lower()}/{version}'

    result = [
        "DMI standalone distribution: third-party dependency notices",
        "Generated from the restored packages for this build. Includes development-only dependencies.",
        "License expressions/URLs are an index, not a substitute for reviewing redistribution obligations.",
        "",
    ]
    for name, relative in sorted(packages.items()):
        package = next((folder / relative for folder in folders if (folder / relative).is_dir()), None)
        if package is None:
            raise ValueError(f"Missing restored package for notices: {name}")
        spec = next(package.glob("*.nuspec"))
        metadata = ET.parse(spec).getroot().find("{*}metadata")
        result.extend(["=" * 72, name])
        for field in ("authors", "copyright", "license", "licenseUrl", "projectUrl"):
            node = metadata.find("{*}" + field)
            if node is not None and node.text:
                result.append(f"{field}: {node.text}")
        license_node = metadata.find("{*}license")
        texts = {p for p in package.iterdir() if p.is_file()
                 and re.match(r"(?i)^(licen[sc]e|copying|notice|third.party.notice)", p.name)}
        if license_node is not None and license_node.get("type") == "file":
            texts.add(package / license_node.text)
        for text in sorted(texts):
            result.extend(["", f"--- {text.relative_to(package)} ---",
                           text.read_text(encoding="utf-8-sig"), ""])
    return "\n".join(result) + "\n"


def package_cli(args):
    release_version(args.tag)
    executable = "dmi.exe" if args.rid.startswith("win-") else "dmi"
    if not (args.publish / executable).is_file():
        raise ValueError(f"Missing executable: {args.publish / executable}")
    # A standalone archive must not silently omit a runtime dependency.
    unexpected = [p.name for p in args.publish.iterdir()
                  if p.name != executable and p.suffix.lower() not in (".pdb", ".xml")]
    if unexpected:
        raise ValueError(f"Standalone publish produced unexpected sidecars: {unexpected}")
    args.output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as directory:
        stage = Path(directory)
        shutil.copy2(args.publish / executable, stage / executable)
        (stage / executable).chmod(0o755)
        (stage / "THIRD-PARTY-NOTICES.txt").write_text(
            third_party_notices(args.assets, args.rid), encoding="utf-8")
        if (ROOT / "LICENSE").is_file():
            shutil.copyfile(ROOT / "LICENSE", stage / "LICENSE")
        name = f"dmi-{args.tag}-{args.rid}"
        if args.rid.startswith("win-"):
            archive = args.output / (name + ".zip")
            with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as bundle:
                for file in sorted(stage.iterdir()):
                    bundle.write(file, file.name)
        else:
            archive = args.output / (name + ".tar.gz")
            with tarfile.open(archive, "w:gz") as bundle:
                for file in sorted(stage.iterdir()):
                    bundle.add(file, arcname=file.name)
        print(archive)


def smoke(executable, version):
    executable = executable.resolve()
    with tempfile.TemporaryDirectory() as directory:
        home = Path(directory)
        env = {k: v for k, v in os.environ.items() if not k.startswith(("DMI_", "DOTNET_"))}
        env.update(HOME=str(home), USERPROFILE=str(home), LOCALAPPDATA=str(home / "local"),
                   APPDATA=str(home / "roaming"), XDG_DATA_HOME=str(home / "data"),
                   DMI_CONFIG_DIR=str(home / "config"), DMI_CACHE_DIR=str(home / "cache"),
                   DOTNET_ROOT=str(home / "no-dotnet"), DOTNET_MULTILEVEL_LOOKUP="0",
                   DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(home / "extract"))
        for path in ("local", "roaming", "data"):
            (home / path).mkdir()

        def run(*command, code=0):
            result = subprocess.run([str(executable), *command], cwd=home, env=env,
                                    capture_output=True, text=True, timeout=60)
            if result.returncode != code or result.stderr:
                raise ValueError(f"Smoke failed: {command}: {result.returncode}\n{result.stdout}\n{result.stderr}")
            return result.stdout

        if run("--version").strip() != version:
            raise ValueError("Executable version does not match the release.")
        if "history" not in run("--help"):
            raise ValueError("CLI help is incomplete.")
        run("location", "set", "home", "--lat", "55", "--lon", "12", "--json")
        locations = json.loads(run("location", "list", "--json"))
        if locations["data"][0]["name"] != "home":
            raise ValueError("Location persistence failed.")
        error = json.loads(run("history", "--station", "06180", "--date", "2999-01-01", "--json", code=2))
        if error["error"]["code"] != "invalid_arguments":
            raise ValueError("Incomplete climate day was not refused.")
        # Seed the real HTTP cache: exercise Core parsing + CLI weather rendering offline.
        now = datetime.datetime.now(datetime.timezone.utc).isoformat()
        def seed(path, query, body):
            from urllib.parse import quote
            url = "https://opendataapi.dmi.dk" + path + "?" + "&".join(sorted(
                quote(k, safe="") + "=" + quote(v, safe="") for k, v in query.items()))
            key = hashlib.sha256((url + "|json").encode()).hexdigest().upper()
            cache = home / "cache"
            cache.mkdir(exist_ok=True)
            (cache / (key + ".json")).write_text(json.dumps({
                "Url": url, "RetrievedAt": now, "Body": json.dumps(body), "ContentType": "application/json"
            }), encoding="utf-8")
        seed("/v2/metObs/collections/station/items", {"limit": "1000"}, {"features": [{
            "geometry": {"coordinates": [12, 55]}, "properties": {
                "stationId": "06180", "name": "Offline fixture", "parameterId": ["temp_dry"],
                "validFrom": None, "validTo": None, "operationFrom": None, "operationTo": None
            }}]})
        seed("/v2/metObs/collections/observation/items",
             {"stationId": "06180", "parameterId": "temp_dry", "sortorder": "observed,DESC", "limit": "1"},
             {"features": [{"id": "offline", "properties": {
                 "stationId": "06180", "parameterId": "temp_dry", "value": 12.5, "observed": now
             }}]})
        weather = json.loads(run("now", "--station", "06180", "--json"))
        if weather["data"]["value"] != 12.5 or weather["meta"]["timezone"] != "Europe/Copenhagen":
            raise ValueError("Fixture-backed weather query failed.")
        seed("/v2/climateData/collections/station/items", {"limit": "1000"}, {"features": [{
            "geometry": {"coordinates": [12, 55]}, "properties": {
                "stationId": "06188", "name": "Offline precipitation", "parameterId": ["acc_precip"]
            }}]})
        seed("/v2/climateData/collections/stationValue/items", {
            "stationId": "06188", "parameterId": "acc_precip", "timeResolution": "day",
            "datetime": "2025-01-02T23:00:00.0000000+00:00/2025-01-05T23:00:00.0000000+00:00",
            "limit": "1000"
        }, {"features": [{"id": "precipitation", "properties": {
            "stationId": "06188", "parameterId": "acc_precip", "value": 0.5, "validity": True,
            "from": "2025-01-04T00:00:00.001+01:00", "to": "2025-01-05T00:00:00+01:00"
        }}]})
        expanded = json.loads(run("history", "--station", "06188", "--date", "2025-01-04",
                                  "--metrics", "precipitation", "--require-complete", "--json"))
        if (expanded["meta"]["schemaVersion"] != "2.0"
                or expanded["data"]["days"][0]["fields"]["precipitation_mm"]["value"] != 0.5):
            raise ValueError(f"Expanded fixture-backed weather query failed: schema={expanded['meta']['schemaVersion']}, precipitation={expanded['data']['days'][0]['fields']['precipitation_mm']['value']}")


def verify_cli_assets(directory, tag):
    release_version(tag)
    expected = {f"dmi-{tag}-{rid}" + (".zip" if rid.startswith("win-") else ".tar.gz") for rid in RIDS}
    actual = {p.name for p in directory.iterdir() if p.name != "SHA256SUMS"}
    if actual != expected:
        raise ValueError(f"Incorrect CLI assets: missing={expected - actual}; unexpected={actual - expected}")


def checksums(directory):
    files = sorted(p for p in directory.iterdir() if p.name.endswith((".tar.gz", ".zip", ".nupkg")))
    if not files:
        raise ValueError("No release artifacts were produced.")
    with (directory / "SHA256SUMS").open("w", encoding="ascii", newline="\n") as output:
        for path in files:
            with path.open("rb") as source:
                digest = hashlib.file_digest(source, "sha256").hexdigest()
            output.write(f"{digest}  {path.name}\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    version = commands.add_parser("version")
    version.add_argument("tag")
    version.add_argument("--component", choices=("cli", "core"), default="cli")
    package = commands.add_parser("package-cli")
    package.add_argument("--tag", required=True)
    package.add_argument("--rid", choices=RIDS, required=True)
    package.add_argument("--publish", type=Path, required=True)
    package.add_argument("--output", type=Path, required=True)
    package.add_argument("--assets", type=Path, default=ROOT / "src/DMI.Cli/obj/project.assets.json")
    check = commands.add_parser("checksums")
    check.add_argument("directory", type=Path)
    verify = commands.add_parser("verify-cli-assets")
    verify.add_argument("directory", type=Path)
    verify.add_argument("--tag", required=True)
    test = commands.add_parser("smoke")
    test.add_argument("executable", type=Path)
    test.add_argument("--version", required=True)
    args = parser.parse_args()
    if args.command == "version":
        print(release_version(args.tag, args.component))
    elif args.command == "package-cli":
        package_cli(args)
    elif args.command == "checksums":
        checksums(args.directory)
    elif args.command == "verify-cli-assets":
        verify_cli_assets(args.directory, args.tag)
    else:
        smoke(args.executable, args.version)


if __name__ == "__main__":
    main()
