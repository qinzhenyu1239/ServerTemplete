// node tools/GameProtocolGenerator/Export-LoginProtocol.mjs [TowerDefence root]
// Regenerate only the existing login and logout contracts in the shared Unity files.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const folder = resolve(process.argv[2] || 'D:/Zombie_Client/TowerDefence',
    'Assets/Rogue/Scripts/HotUpdate/Game/Protocol/Messages');
const source = 'GameServer/src/Game/Datas/Messages/AuthMessage.cs';
const auth = readFileSync(resolve(root, source));
const read = name => readFileSync(resolve(folder, name), 'utf8').replaceAll('\r\n', '\n');
let dto = read('AuthMessage.Generated.cs');
let codec = read('GeneratedProtocol.Generated.cs');
let json = read('protocol-manifest.json');
const manifest = JSON.parse(json);
const hash = createHash('sha256').update(auth).digest('hex');
json = json.replace(`"${source}": "${manifest.source_sha256[source]}"`, `"${source}": "${hash}"`);
manifest.source_sha256[source] = hash;

function replaceOne(text, pattern, replacement) {
    const matches = [...text.matchAll(new RegExp(pattern, 'g'))];
    assert.equal(matches.length, 1, `Expected one match for ${pattern}`);
    return text.replace(matches[0][0], () => replacement);
}

const indent = (text, spaces) => text.replace(/^./gm, first => ' '.repeat(spaces) + first);
const primitive = { int: 'Int32', long: 'Int64', string: 'String' };
function generateCodec({name, fields}) {
    const writers = [], readers = [];
    for (const field of fields) {
        const {type, number} = field;
        const value = 'message.' + field.name;
        const method = primitive[type];
        assert(method || type === 'AccountInfo', 'Unsupported field type ' + type);
        const wire = type === 'string' || !method ? 2 : 0;
        const write = method
            ? `output.WriteTag(${number}, (WireFormat.WireType)${wire});\noutput.Write${method}(${value});`
            : `WriteNested(output, ${number}, ${value}, Write${type});`;
        // Leave new account IDs off password-only and access-token-only requests.
        const skip = wire === 2 ? 'null' : name.startsWith('Req') && field.name === 'accountId' ? '0' : null;
        writers.push(skip ? `if (${value} != ${skip})\n{\n${indent(write, 4)}\n}` : write);
        const read = method ? `input.Read${method}()` : `ReadNested(input, Read${type})`;
        readers.push(`case ${number * 8 + wire}:\n    ${value} = ${read};\n    break;`);
    }
    return `        private static void Write${name}(CodedOutputStream output, ${name} message)
        {
${indent(writers.join('\n'), 12)}
        }

        private static ${name} Read${name}(CodedInputStream input)
        {
            var message = new ${name}();
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                switch (tag)
                {
${indent(readers.join('\n'), 20)}
                    default: input.SkipLastField(); break;
                }
            }
            return message;
        }`;
}

for (const name of ['ReqUserLogin', 'ResUserLogin', 'ReqUserLogout']) {
    const contract = manifest.contracts.find(c => c.name === name);
    assert.equal(contract.source, 'AuthMessage.cs');
    const pattern = new RegExp(String.raw`\[MessageMeta\(\(short\)Module\.${contract.module},\s*\(short\)Cmd\.${contract.command}\)\]\s*public (?:sealed )?class ${name} : Message\s*\{([^}]*)\}`);
    const body = auth.toString().match(pattern)?.[1];
    assert(body, 'Missing or changed server contract ' + name);
    const fields = [...body.matchAll(/\[WireField\((\d+)\)\]\s+public\s+(\w+)\s+(\w+)(?:\s*=\s*([^;]+))?;/g)]
        .map(([,number,type,field,initial]) => ({
            number: +number, type, name: field, default: initial ?? null,
            required: name === 'ResUserLogin' && field === 'status'
        }));
    assert.equal(fields.length, body.match(/\[WireField/g).length, 'Unsupported field syntax');
    assert.equal(fields.length, new Set(fields.map(f => f.number)).size, 'Repeated field number');
    for (const old of contract.fields) {
        const field = fields.find(f => f.number === old.number);
        assert(field && field.name === old.name && field.type === old.type, `Changed tag ${name}.${old.name}`);
    }
    contract.fields = fields;
    json = replaceOne(json, String.raw`    \{\n      "name": "${name}",[\s\S]*?\n    \}`,
        indent(JSON.stringify(contract, null, 2), 4));
    const members = fields.map(f =>
        `        // ProtoMember(${f.number})${f.required ? '; required' : ''}\n        public ${f.type} ${f.name}${f.default ? ' = ' + f.default : ''};`);
    dto = replaceOne(dto, String.raw`    public sealed class ${name}\n    \{[\s\S]*?\n    \}`,
        `    public sealed class ${name}\n    {\n${members.join('\n')}\n    }`);
    codec = replaceOne(codec, String.raw`        private static void Write${name}\([\s\S]*?\n        private static ${name} Read${name}\([\s\S]*?return message;\n        \}`,
        generateCodec(contract));
}
assert.deepEqual(JSON.parse(json), manifest);
for (const [name, output] of Object.entries({
    'AuthMessage.Generated.cs': dto, 'GeneratedProtocol.Generated.cs': codec, 'protocol-manifest.json': json
})) {
    const path = resolve(folder, name);
    const original = readFileSync(path, 'utf8');
    if (original.replaceAll('\r\n', '\n') === output) continue;
    writeFileSync(path, original.includes('\r\n') ? output.replaceAll('\n', '\r\n') : output);
    console.log('Generated', name);
}
