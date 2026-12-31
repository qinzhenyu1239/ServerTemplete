// node tools/GameProtocolGenerator/Export-LoginProtocol.mjs [TowerDefence root]
// Incremental export of login, logout and personal center contracts into shared Unity files.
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
const constantsPath = 'GameServer/src/Game/Constants.cs';
const constants = readFileSync(resolve(root, constantsPath));
const read = name => readFileSync(resolve(folder, name), 'utf8').replaceAll('\r\n', '\n');
let dto = read('AuthMessage.Generated.cs');
let codec = read('GeneratedProtocol.Generated.cs');
let ids = read('ProtocolIds.Generated.cs');
let json = read('protocol-manifest.json');
const manifest = JSON.parse(json);
for (const [file, data] of [[source, auth], [constantsPath, constants]]) {
    const hash = createHash('sha256').update(data).digest('hex');
    json = json.replace(`"${file}": "${manifest.source_sha256[file]}"`, `"${file}": "${hash}"`);
    manifest.source_sha256[file] = hash;
}

function replaceOne(text, pattern, replacement) {
    const matches = [...text.matchAll(new RegExp(pattern, 'g'))];
    assert.equal(matches.length, 1, `Expected one match for ${pattern}`);
    return text.replace(matches[0][0], match => typeof replacement === 'function' ? replacement(match) : replacement);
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

function syncEnum(group, after, keys) {
    const values = manifest.enums[group];
    const block = String.raw`    public enum ${group}\n    \{[\s\S]*?\n    \}`;
    ids = replaceOne(ids, block, text => {
        for (const key of keys) {
            const pattern = new RegExp(String.raw`\b${key}\s*=\s*(-?\d+),`);
            const number = Number(constants.toString().match(pattern)?.[1]);
            assert(Number.isInteger(number), 'Missing server constant ' + key);
            if (key in values) {
                assert.equal(values[key], number, 'Changed command or status ' + key);
                assert.equal(Number(text.match(pattern)?.[1]), number, 'Unity constant mismatch ' + key);
            } else {
                assert(!Object.values(values).includes(number) && !text.includes(` = ${number},`), 'ID collision for ' + key);
                text = replaceOne(text, `        ${after} = ${values[after]},`, line => line + `\n        ${key} = ${number},`);
                json = replaceOne(json, `      "${after}": ${values[after]},`, line => line + `\n      "${key}": ${number},`);
                values[key] = number;
            }
            after = key;
        }
        return text;
    });
}

const personal = ['ReqChangePassword', 'ResChangePassword', 'ReqCancelAccount', 'ResCancelAccount'];
const bodyPattern = name => String.raw`    public sealed class ${name}\n    \{[\s\S]*?\n    \}`;
const codecPattern = name => String.raw`        private static void Write${name}\([\s\S]*?\n        private static ${name} Read${name}\([\s\S]*?return message;\n        \}`;
const jsonPattern = name => String.raw`    \{\n      "name": "${name}",[\s\S]*?\n    \}`;
const commands = [];
let after = 'ResUserLogout', added = 0;
for (const name of ['ReqUserLogin', 'ResUserLogin', 'ReqUserLogout', ...personal]) {
    const pattern = new RegExp(String.raw`\[MessageMeta\(\(short\)Module\.AUTH,\s*\(short\)Cmd\.(\w+)\)\]\s*public (?:sealed )?class ${name} : Message\s*\{([^}]*)\}`);
    const [,command,body] = auth.toString().match(pattern) ?? [];
    assert(body, 'Missing server contract ' + name);
    const previous = manifest.contracts.find(c => c.name === name);
    const contract = previous ?? { name, source: 'AuthMessage.cs', module: 'AUTH', command, fields: [] };
    assert.equal(contract.source, 'AuthMessage.cs');
    assert.equal(contract.module, 'AUTH');
    assert.equal(contract.command, command);
    if (personal.includes(name)) commands.push(command);
    const fields = [...body.matchAll(/\[WireField\((\d+)\)\]\s+public\s+(\w+)\s+(\w+)(?:\s*=\s*([^;]+))?;/g)]
        .map(([,number,type,field,initial]) => ({
            number: +number, type, name: field, default: initial ?? null,
            required: field === 'status' || (personal.includes(name) && name.startsWith('Req'))
        }));
    assert.equal(fields.length, body.match(/\[WireField/g).length, 'Unsupported field syntax');
    assert.equal(fields.length, new Set(fields.map(f => f.number)).size, 'Repeated field number');
    for (const old of contract.fields) {
        const field = fields.find(f => f.number === old.number);
        assert(field && field.name === old.name && field.type === old.type, `Changed tag ${name}.${old.name}`);
    }
    contract.fields = fields;
    const entry = indent(JSON.stringify(contract, null, 2), 4);
    const members = fields.map(f =>
        `        // ProtoMember(${f.number})${f.required ? '; required' : ''}\n        public ${f.type} ${f.name}${f.default ? ' = ' + f.default : ''};`);
    const bodyText = `    public sealed class ${name}\n    {\n${members.join('\n')}\n    }`;
    if (previous) {
        json = replaceOne(json, jsonPattern(name), entry);
        dto = replaceOne(dto, bodyPattern(name), bodyText);
        codec = replaceOne(codec, codecPattern(name), generateCodec(contract));
    } else {
        assert(personal.includes(name) && !dto.includes('public sealed class ' + name));
        const index = manifest.contracts.findIndex(c => c.name === after);
        assert(index >= 0);
        manifest.contracts.splice(index + 1, 0, contract);
        json = replaceOne(json, jsonPattern(after), block => block + ',\n' + entry);
        dto = replaceOne(dto, bodyPattern(after), block =>
            block + `\n\n    // Source: AuthMessage.cs; Module.AUTH / Cmd.${command}\n${bodyText}`);
        codec = replaceOne(codec, codecPattern(after), block => block + '\n\n' + generateCodec(contract));
        const line = `            registry.Register<${name}>((byte)Module.AUTH, (ushort)Cmd.${command}, Write${name}, Read${name});`;
        codec = replaceOne(codec, String.raw`            registry\.Register<${after}>[^\n]+`, block => block + '\n' + line);
        added++;
    }
    if (personal.includes(name)) after = name;
}
syncEnum('Cmd', 'eUserLogoutRes', commands);
syncEnum('Respones', 'RequestRateLimited', ['NewPasswordSameAsOld', 'AccountCancelled']);
// Unity also registers contracts outside this manifest, so preserve the existing difference.
codec = codec.replace(/((?:Contract|Message)Count = )(\d+);/g, (_, prefix, n) => prefix + (+n + added) + ';');
for (const key of ['contract_count', 'message_count']) {
    manifest[key] += added;
    json = replaceOne(json, `"${key}": \\d+`, `"${key}": ${manifest[key]}`);
}
assert.equal(manifest.contract_count, manifest.contracts.length);
assert.equal(manifest.message_count, manifest.contracts.filter(c => c.command).length);
assert.deepEqual(JSON.parse(json), manifest);
for (const [name, output] of Object.entries({
    'AuthMessage.Generated.cs': dto, 'GeneratedProtocol.Generated.cs': codec,
    'ProtocolIds.Generated.cs': ids, 'protocol-manifest.json': json
})) {
    const path = resolve(folder, name);
    const original = readFileSync(path, 'utf8');
    if (original.replaceAll('\r\n', '\n') === output) continue;
    writeFileSync(path, original.includes('\r\n') ? output.replaceAll('\n', '\r\n') : output);
    console.log('Generated', name);
}
