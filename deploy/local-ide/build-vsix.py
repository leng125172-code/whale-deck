#!/usr/bin/env python3
"""Package the dependency-free desktop extension as a local VSIX."""

import argparse
import json
import os
from pathlib import Path
import tempfile
import xml.etree.ElementTree as Xml
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

source = Path(__file__).resolve().parent / 'vscode'
manifest = json.loads((source / 'package.json').read_text(encoding='utf-8'))
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('output', nargs='?', type=Path,
                    default=Path(f"{manifest['name']}-{manifest['version']}.vsix"))
output = parser.parse_args().output.resolve()

package = Xml.Element('PackageManifest', Version='2.0.0', xmlns='http://schemas.microsoft.com/developer/vsx-schema/2011')
metadata = Xml.SubElement(package, 'Metadata')
Xml.SubElement(metadata, 'Identity', Id=manifest['name'], Publisher=manifest['publisher'], Version=manifest['version'])
Xml.SubElement(metadata, 'DisplayName').text = manifest['displayName']
properties = Xml.SubElement(metadata, 'Properties')
Xml.SubElement(properties, 'Property', Id='Microsoft.VisualStudio.Code.Engine', Value=manifest['engines']['vscode'])
installation = Xml.SubElement(package, 'Installation')
Xml.SubElement(installation, 'InstallationTarget', Id='Microsoft.VisualStudio.Code')
assets = Xml.SubElement(package, 'Assets')
Xml.SubElement(assets, 'Asset', Type='Microsoft.VisualStudio.Code.Manifest', Path='extension/package.json', Addressable='true')

types = Xml.Element('Types', xmlns='http://schemas.openxmlformats.org/package/2006/content-types')
for extension, content in [('vsixmanifest', 'text/xml'), ('json', 'application/json'),
                           ('cjs', 'application/javascript'), ('md', 'text/markdown')]:
    Xml.SubElement(types, 'Default', Extension=extension, ContentType=content)

entries = [('extension.vsixmanifest', Xml.tostring(package, encoding='utf-8', xml_declaration=True)),
           ('[Content_Types].xml', Xml.tostring(types, encoding='utf-8', xml_declaration=True))]
for name in ('package.json', 'extension.cjs', 'transport.cjs', 'debug.cjs', 'README.md'):
    entries.append(('extension/' + name, (source / name).read_bytes()))

with tempfile.TemporaryDirectory(dir=output.parent) as stage:
    candidate = Path(stage) / output.name
    with ZipFile(candidate, 'x') as archive:
        for name, content in entries:
            entry = ZipInfo(name)
            entry.external_attr = 0o100644 << 16
            archive.writestr(entry, content, compress_type=ZIP_DEFLATED)
    os.link(candidate, output)
print(output)
