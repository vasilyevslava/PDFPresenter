#!/usr/bin/env python3
"""Include the notices from the exact published packages and export their SBOM."""

import argparse
import base64
import json
import re
import shutil
import xml.etree.ElementTree as ET
from pathlib import Path


def package_directory(nuget_root, name, version):
    return nuget_root / name.lower() / version.lower()


def license_files(package, name, version, bundled):
    files = sorted(
        path for path in package.iterdir()
        if path.is_file() and re.match(r"^(license|third[-_. ]?party|notices?(\.|$)|copying|copyright)", path.name, re.I)
    )
    if files:
        return files

    if name.lower().startswith("bblanchon.pdfium."):
        return [bundled.parent / "psi" / f"PDFium-{version}-NOTICES.txt"]

    fallback = {
        "avalonia": "Avalonia.txt",
        "microcom": "MicroCom.txt",
        "tmds": "Tmds.DBus.txt",
    }.get(name.split(".")[0].lower())
    if not fallback:
        raise ValueError(f"No redistributable license text found for {name} in {package}")
    return [bundled / fallback]


def component(name, version, library, package, paths):
    purl = f"pkg:nuget/{name}@{version}"
    entry = {
        "bom-ref": purl, "type": "library", "name": name, "version": version, "purl": purl,
        "properties": [{"name": "pdfpresenter:license-file", "value": path} for path in paths],
    }
    digest = library.get("sha512", "").removeprefix("sha512-")
    if digest:
        entry["hashes"] = [{"alg": "SHA-512", "content": base64.b64decode(digest, validate=True).hex()}]
    nuspec = package / f"{name.lower()}.nuspec"
    if nuspec.exists():
        metadata = ET.parse(nuspec).getroot().find("{*}metadata")
        license_info = metadata.find("{*}license")
        if license_info is not None and license_info.get("type") == "expression":
            entry["licenses"] = [{"expression": license_info.text}]
        repository = metadata.find("{*}repository")
        if repository is not None and repository.get("url"):
            entry["externalReferences"] = [{"type": "vcs", "url": repository.get("url")}]
            if repository.get("commit"):
                entry["properties"].append({"name": "pdfpresenter:source-commit", "value": repository.get("commit")})
    return entry


def inventory(publish, nuget_root, output):
    project = Path(__file__).resolve().parent
    legal = publish / "licenses"
    legal.mkdir(exist_ok=True)
    shutil.copyfile(project / "LICENSE.txt", publish / "LICENSE.txt")
    deps = json.loads((publish / "PdfPresenter.deps.json").read_text(encoding="utf-8-sig"))
    target = deps["runtimeTarget"]["name"]
    rid = target.split("/")[1]
    libraries = deps["libraries"]
    components = {}
    notices = [
        "PDFPresenter — third-party notices",
        f"Platform: {rid}",
        "",
        "License and attribution texts are in the sibling licenses directory.",
        "Native third-party attributions follow their distributing packages.",
        "",
    ]
    app = None
    for key, library in sorted(libraries.items(), key=lambda item: item[0].lower()):
        raw_name, version = key.rsplit("/", 1)
        if raw_name == "PdfPresenter" and library["type"] == "project":
            app = {"bom-ref": f"PDFPresenter/{version}", "type": "application", "name": "PDFPresenter", "version": version}
            components[key] = app
            continue
        name = raw_name.removeprefix("runtimepack.")
        package = package_directory(nuget_root, name, version)
        sources = license_files(package, name, version, project.parent / "licenses")
        paths = []
        for source in sources:
            file = legal / f"{name}-{source.name}"
            shutil.copyfile(source, file)
            paths.append(f"licenses/{file.name}")
        components[key] = component(name, version, library, package, paths)
        notices.append(f"{name} {version} — {', '.join(paths)}")

    if app is None:
        raise ValueError("PDFPresenter was not found in the publish manifest")
    by_name = {key.split("/")[0].lower(): value["bom-ref"] for key, value in components.items()}
    graph = []
    for key, value in deps["targets"][target].items():
        if key not in components:
            continue
        dependencies = {by_name[name.lower()] for name in value.get("dependencies", {}) if name.lower() in by_name}
        if components[key] is app:
            dependencies.update(value["bom-ref"] for key, value in components.items() if key.startswith("runtimepack."))
        graph.append({"ref": components[key]["bom-ref"], "dependsOn": sorted(dependencies)})

    (publish / "THIRD-PARTY-NOTICES.txt").write_text("\n".join(notices) + "\n", encoding="utf-8")
    output.mkdir(parents=True, exist_ok=True)
    sbom = {
        "bomFormat": "CycloneDX",
        "specVersion": "1.6",
        "version": 1,
        "metadata": {
            "component": app,
            "properties": [{"name": "pdfpresenter:runtime-identifier", "value": rid}],
        },
        "components": [entry for entry in components.values() if entry is not app],
        "dependencies": graph,
    }
    (output / f"SBOM-{rid}.cdx.json").write_text(json.dumps(sbom, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("publish", type=Path)
    parser.add_argument("nuget_root", type=Path)
    parser.add_argument("output", type=Path)
    arguments = parser.parse_args()
    inventory(arguments.publish, arguments.nuget_root, arguments.output)
