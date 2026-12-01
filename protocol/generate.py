"""Writes src/Protocol/OlympusPackets.cs from protocol/olympus-packets.json.

The table is shared with the OlympusPlus client. Copy the client's table here, then run: python3 protocol/generate.py
"""
import json, os, re

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
table = json.load(open(os.path.join(ROOT, 'protocol/olympus-packets.json')))


def short(name):
    return re.sub(r'(MessageComposer|Composer|MessageEvent|Event)$', '', name)


def block(title, doc, entries):
    lines = [f'/// <summary>{doc}</summary>', f'public static class {title}', '{']
    for e in entries:
        origin = f"Arcturus {e['arcturusId']}" if e.get('arcturusId') is not None else 'OlympusPlus only'
        lines.append(f"    /// <summary>{e['name']} ({origin}).</summary>")
        lines.append(f"    public const uint {short(e['name'])} = {e['id']};")
    lines.append('}')
    return lines


out = ['// Generated from protocol/olympus-packets.json by protocol/generate.py. Do not edit by hand.', '', 'namespace OlympusPlus.Protocol;', '']
out += block('Incoming', 'Packets the client sends. Each name is the client composer without its suffix.', table['clientToServer'])
out += ['']
out += block('Outgoing', 'Packets the client reads. Each name is the client event without its suffix.', table['serverToClient'])
os.makedirs(os.path.join(ROOT, 'src/Protocol'), exist_ok=True)
open(os.path.join(ROOT, 'src/Protocol/OlympusPackets.cs'), 'w').write('\n'.join(out) + '\n')
print('wrote', len(table['clientToServer']) + len(table['serverToClient']), 'ids')
