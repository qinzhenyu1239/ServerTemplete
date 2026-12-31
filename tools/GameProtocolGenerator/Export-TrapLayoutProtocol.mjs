// node tools/GameProtocolGenerator/Export-TrapLayoutProtocol.mjs [TowerDefence root]
// Incremental export following Export-AFKProtocol.mjs. The layout DTOs and codecs share one Unity file.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const client = resolve(process.argv[2] || 'D:/Zombie_Client/TowerDefence',
    'Assets/Rogue/Scripts/HotUpdate/Game/Protocol/Messages');
const read = file => readFileSync(resolve(client, file), 'utf8').replaceAll('\r\n', '\n');
const original = read('protocol-manifest.json');
const manifest = JSON.parse(original);
const source = 'TrapLayoutMessage.cs';
function input(file) {
    const data = readFileSync(resolve(root, file));
    manifest.source_sha256[file] = createHash('sha256').update(data).digest('hex');
    return data.toString();
}
const text = input('GameServer/src/Game/Datas/Messages/' + source);
const constants = input('GameServer/src/Game/Constants.cs');
const prior = manifest.contracts.filter(c => c.source === source);
const contracts = [];
const commands = [];
let ids = read('ProtocolIds.Generated.cs');
for (const [,module,command,name,body] of text.matchAll(/\[WireMessage\]\s*(?:\[MessageMeta\(\(short\)Module\.(\w+),\s*\(short\)Cmd\.(\w+)\)\]\s*)?public sealed class (\w+)(?: : Message)?\s*\{([^}]*)\}/g)) {
    const fields = [...body.matchAll(/\[WireField\((\d+)\)\]\s+public\s+([\w<>]+)\s+(\w+)(?:\s*=\s*(new\(\)))?;/g)]
        .map(([,number,type,name,init]) => {
            assert.equal(type.startsWith('List<'), !!init, 'Only lists should use new()');
            return {number:+number,type,name,default:null,required:false};
        });
    assert.equal(fields.length, (body.match(/\[WireField/g) || []).length, 'Unsupported field syntax');
    assert.equal(fields.length, new Set(fields.map(f => f.number)).size, 'Duplicate field number');
    contracts.push({name,source,module:module ?? null,command:command ?? null,fields});
    if (!command) continue;
    const pattern = new RegExp('\\b' + command + '\\s*=\\s*(\\d+)');
    const id = Number(constants.match(pattern)?.[1]);
    assert(id > 0 && id < 65536, 'Missing command: ' + command);
    if (ids.match(pattern)) assert.equal(+ids.match(pattern)[1], id);
    else {
        assert(!ids.includes(' = ' + id + ','), 'Command conflict: ' + command);
        ids = ids.replace(/(public enum Cmd\n    \{[\s\S]*?)(\n    \})/, '$1\n        ' + command + ' = ' + id + ',$2');
        assert(ids.match(pattern));
    }
    manifest.enums.Cmd[command] = id;
    commands.push('            registry.Register<' + name + '>((byte)Module.' + module + ', (ushort)Cmd.' + command + ', Write' + name + ', Read' + name + ');');
}
assert.equal(contracts.length, (text.match(/\[WireMessage\]/g) || []).length);
assert(prior.length && prior.every(old => contracts.some(c => c.name === old.name && c.command === old.command)));
const index = manifest.contracts.indexOf(prior[0]);
assert.deepEqual(manifest.contracts.splice(index, prior.length, ...contracts), prior);
manifest.contract_count = manifest.contracts.length;
manifest.message_count = manifest.contracts.filter(c => c.command).length;

const scalars = { int:'Int32', ulong:'UInt64', long:'Int64', bool:'Bool', string:'String' };
const dtos = [], codecs = [];
for (const {name, fields} of contracts) {
    dtos.push('    public sealed class ' + name, '    {');
    codecs.push('        private static void Write' + name + '(CodedOutputStream output, ' + name + ' message)', '        {');
    const cases = [];
    for (const f of fields) {
        const value = 'message.' + f.name;
        const list = f.type.match(/^List<(\w+)>$/)?.[1];
        const type = list || f.type, method = scalars[type];
        const varint = method && type !== 'string';
        const tag = f.number * 8 + (varint ? 0 : 2);
        dtos.push('        public ' + f.type + ' ' + f.name + (list ? ' = new()' : '') + ';');
        if (method) {
            const write = 'output.WriteTag(' + f.number + ', WireFormat.WireType.' + (varint ? 'Varint' : 'LengthDelimited') + ');';
            if (list || !varint)
                codecs.push(list ? '            foreach (' + type + ' value in ' + value + ')' : '            if (' + value + ' != null)',
                    '            {', '                ' + write, '                output.Write' + method + '(' + (list ? 'value' : value) + ');', '            }');
            else codecs.push('            ' + write, '            output.Write' + method + '(' + value + ');');
        } else {
            assert(manifest.contracts.some(c => c.name === type), 'Unknown nested type: ' + type);
            const nested = 'WriteNested(output, ' + f.number + ', ' + (list ? 'value' : value) + ', Write' + type + ');';
            if (list) codecs.push('            foreach (var value in ' + value + ')', '                ' + nested);
            else codecs.push('            if (' + value + ' != null) ' + nested);
        }
        const readValue = method ? 'input.Read' + method + '()' : 'ReadNested(input, Read' + type + ')';
        cases.push('                    case ' + tag + ': ' + value + (list ? '.Add(' + readValue + ')' : ' = ' + readValue) + '; break;');
    }
    dtos.push('    }', '');
    codecs.push('        }', '', '        private static ' + name + ' Read' + name + '(CodedInputStream input)', '        {',
        '            var message = new ' + name + '();', '            uint tag;', '            while ((tag = input.ReadTag()) != 0)',
        '            {', '                switch (tag)', '                {', ...cases, '                    default: input.SkipLastField(); break;',
        '                }', '            }', '            return message;', '        }', '');
}

const layout = ['// <auto-generated from Game/Datas/Messages/' + source + ' />', 'using System.Collections.Generic;', 'using Google.Protobuf;', '',
    'namespace TowerDefence.Networking.Messages', '{', ...dtos, '    public static partial class GeneratedProtocol', '    {',
    '        private static void RegisterTrapLayoutMessages(MessageRegistry registry)', '        {', ...commands, '        }', '',
    ...codecs.slice(0, -1), '    }', '}', ''].join('\n');
// Registry totals include contracts outside this manifest. Apply only this family's delta.
const delta = {ContractCount:contracts.length - prior.length, MessageCount:commands.length - prior.filter(c => c.command).length};
const registry = read('GeneratedProtocol.Generated.cs').replace(/((ContractCount|MessageCount) = )(\d+)/g,
    (_,prefix,key,count) => prefix + (+count + delta[key]));
assert(registry.includes('RegisterTrapLayoutMessages(registry);'));
// Preserve compact formatting of unrelated contract entries.
const section = /("contracts": \[\n)([\s\S]+?)(\n  \],)/;
const blocks = original.match(section)[2].split(/,\n(?=\s*\{\n      "name": )/);
blocks.splice(index, prior.length, ...contracts.map(c => JSON.stringify(c, null, 2).replace(/^/gm, '    ')));
const updated = JSON.stringify(manifest, null, 2).replace(section, (_,head,body,tail) => head + blocks.join(',\n') + tail) + '\n';
assert.deepEqual(JSON.parse(updated), manifest);

for (const [file, output] of Object.entries({'TrapLayoutMessage.Generated.cs':layout, 'ProtocolIds.Generated.cs':ids,
    'GeneratedProtocol.Generated.cs':registry, 'protocol-manifest.json':updated})) {
    const path = resolve(client, file);
    if (read(file) === output) continue;
    writeFileSync(path, readFileSync(path, 'utf8').includes('\r\n') ? output.replaceAll('\n', '\r\n') : output);
    console.log('Generated', file);
}
