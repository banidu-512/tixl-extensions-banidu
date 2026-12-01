#!/usr/bin/env python3
"""Packs every extension folder into the source package TiXL installs from a registry.

The archive holds the project files at its root and a nuspec whose packageType is
TixlProject, the shape Share Project produces: TiXL unzips it into <settings>/Extensions
and compiles it there against the running editor.

usage: pack-extensions.py <output folder> [--editor-version 4.4.0.17]
"""
import hashlib
import json
import os
import sys
import zipfile
import xml.etree.ElementTree as ET
from datetime import date
from xml.sax.saxutils import escape

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ZIP_TIMESTAMP = (2020, 1, 1, 0, 0, 0)
CONTENT_DIRS = ['Symbols', 'Assets', 'dependencies', '.meta']
IGNORED = {'shadertoolsconfig.json', '.gitattributes', '.git'}


def props(csproj):
    root = ET.parse(csproj).getroot()

    def value(tag):
        el = root.find('.//{*}' + tag)
        return el.text.strip() if el is not None and el.text else None

    deps = []
    for el in root.iter('PackageReference'):
        deps.append((el.get('Include'), el.get('Version')))
    return {
        'id': value('TixlExtensionId'), 'version': value('VersionPrefix') or '1.0.0',
        'title': value('Title'), 'description': value('Description') or '',
        'licence': value('PackageLicenseExpression') or 'MIT',
        'platforms': [p for p in (value('TixlPlatforms') or '').split(';') if p],
        'deps': deps,
    }


def collect(folder):
    files = []
    for name in os.listdir(folder):
        path = os.path.join(folder, name)
        if name.endswith('.csproj') or name == 'Directory.Build.props':
            files.append(name)
        elif name.endswith('.cs'):
            files.append(name)
        elif name in CONTENT_DIRS and os.path.isdir(path):
            files.extend(walk(folder, path, compile_only=False))
        elif os.path.isdir(path) and not name.startswith('.') and name not in ('bin', 'obj'):
            # Buildable helper folders (the isolated Assimp host, the vendored OMT wrapper).
            files.extend(walk(folder, path, compile_only=False))
    return files


def walk(root, directory, compile_only=True):
    out = []
    for base, dirs, names in os.walk(directory):
        dirs[:] = [d for d in dirs if d not in ('bin', 'obj', '.temp')]
        for name in names:
            if name in IGNORED:
                continue
            if compile_only and not name.endswith('.cs'):
                continue
            out.append(os.path.relpath(os.path.join(base, name), root).replace(os.sep, '/'))
    return out


def nuspec(meta, files):
    lines = ['<?xml version="1.0" encoding="utf-8"?>',
             '<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">',
             '  <metadata>',
             f'    <id>{escape(meta["id"])}</id>',
             f'    <version>{escape(meta["version"])}</version>']
    if meta['title']:
        lines.append(f'    <title>{escape(meta["title"])}</title>')
    lines.append(f'    <authors>{escape(meta["id"].split(".")[0])}</authors>')
    lines.append(f'    <description>{escape(meta["description"])}</description>')
    lines.append(f'    <license type="expression">{escape(meta["licence"])}</license>')
    lines.append('    <tags>tixl project</tags>')
    lines.append('    <packageTypes>')
    lines.append('      <packageType name="TixlProject" />')
    lines.append('    </packageTypes>')
    if meta['deps']:
        lines.append('    <dependencies>')
        lines.append('      <group>')
        for dep, version in meta['deps']:
            lines.append(f'        <dependency id="{escape(dep)}" version="{escape(version)}" />')
        lines.append('      </group>')
        lines.append('    </dependencies>')
    lines += ['  </metadata>', '</package>', '']
    return '\n'.join(lines)


def write_package(path, meta, files, folder):
    with zipfile.ZipFile(path, 'w', zipfile.ZIP_DEFLATED) as archive:
        def add(name, data):
            info = zipfile.ZipInfo(name.replace(os.sep, '/'), ZIP_TIMESTAMP)
            info.compress_type = zipfile.ZIP_DEFLATED
            archive.writestr(info, data)

        add(meta['id'] + '.nuspec', nuspec(meta, files).encode('utf-8'))
        add('[Content_Types].xml', b'<?xml version="1.0" encoding="utf-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="nuspec" ContentType="application/octet"/><Default Extension="cs" ContentType="application/octet"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="" ContentType="application/octet"/></Types>')
        add('_rels/.rels', ('<?xml version="1.0" encoding="utf-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Type="http://schemas.microsoft.com/packaging/2010/07/manifest" Target="/' + meta['id'] + '.nuspec" Id="Rmanifest" /></Relationships>').encode('utf-8'))
        for rel in files:
            with open(os.path.join(folder, rel), 'rb') as handle:
                add(rel, handle.read())


def main():
    output = sys.argv[1] if len(sys.argv) > 1 else 'dist'
    editor_version = sys.argv[3] if len(sys.argv) > 3 and sys.argv[2] == '--editor-version' else '4.4.0.17'
    os.makedirs(output, exist_ok=True)
    summary = []
    for name in sorted(os.listdir(ROOT)):
        folder = os.path.join(ROOT, name)
        csproj = os.path.join(folder, name + '.csproj')
        if not os.path.isfile(csproj):
            continue
        meta = props(csproj)
        files = collect(folder)
        file_name = f'{meta["id"]}.{meta["version"]}.nupkg'
        path = os.path.join(output, file_name)
        write_package(path, meta, files, folder)
        with open(path, 'rb') as handle:
            digest = hashlib.sha256(handle.read()).hexdigest()
        summary.append({'name': name, 'id': meta['id'], 'version': meta['version'], 'file': file_name,
                        'size': os.path.getsize(path), 'sha256': digest, 'platforms': meta['platforms']})
        print(f'{file_name}: {len(files)} files, {os.path.getsize(path) / 1e6:.1f} MB')
    with open(os.path.join(output, 'packages.json'), 'w', encoding='utf-8') as out:
        json.dump({'editorVersion': editor_version, 'published': date.today().isoformat(), 'packages': summary}, out, indent=2)
        out.write('\n')


if __name__ == '__main__':
    main()
