import json, os
from datetime import date

root = r'D:\CrossTixlExtensionsBanidu'
data = json.load(open(os.path.join(root, 'dist', 'packages.json'), encoding='utf-8'))
base = 'https://github.com/banidu-512/tixl-extensions-banidu/releases/download'

for p in data['packages']:
    tag = f"{p['name']}-v{p['version']}"
    entry = {
        'version': p['version'],
        'minTixlVersion': data['editorVersion'],
        'url': f'{base}/{tag}/{p["file"]}',
        'size': p['size'],
        'sha256': p['sha256'],
        'published': data['published'],
    }
    path = os.path.join(root, p['name'], 'extension.json')
    doc = {'id': p['id'], 'versions': [entry]}
    open(path, 'w', encoding='utf-8', newline='\n').write(json.dumps(doc, indent=2) + '\n')
    print('versioned:', p['name'], p['version'])
