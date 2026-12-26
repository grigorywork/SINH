const fs = require('node:fs');
const assert = require('node:assert/strict');
const [exePath, icoPath] = process.argv.slice(2);
const exe = fs.readFileSync(exePath);
const ico = fs.readFileSync(icoPath);
const pe = exe.readUInt32LE(0x3c);
assert.equal(exe.toString('latin1', pe, pe + 4), 'PE\0\0');
assert.equal(exe.readUInt16LE(pe + 4), 0x8664);
const optional = pe + 24;
const sectionTable = optional + exe.readUInt16LE(pe + 20);
const sections = Array.from({ length: exe.readUInt16LE(pe + 6) }, (_, index) => {
  const offset = sectionTable + 40 * index;
  return { virtual: exe.readUInt32LE(offset + 12), size: exe.readUInt32LE(offset + 16), file: exe.readUInt32LE(offset + 20) };
});
function fileOffset(rva) {
  const section = sections.find(s => s.virtual <= rva && rva < s.virtual + s.size);
  assert.ok(section, `Missing section for RVA ${rva}`);
  return section.file + rva - section.virtual;
}
const directories = optional + (exe.readUInt16LE(optional) === 0x20b ? 112 : 96);
const resource = fileOffset(exe.readUInt32LE(directories + 16));
function entries(offset) {
  const directory = resource + offset;
  const count = exe.readUInt16LE(directory + 12) + exe.readUInt16LE(directory + 14);
  return Array.from({ length: count }, (_, index) => {
    const entry = directory + 16 + 8 * index;
    return { id: exe.readUInt32LE(entry), offset: exe.readUInt32LE(entry + 4) & 0x7fffffff };
  });
}
function readIconResource(type, id) {
  const types = entries(0).find(entry => entry.id === type);
  assert.ok(types);
  const names = entries(types.offset);
  const name = id === undefined ? names[0] : names.find(entry => entry.id === id);
  assert.ok(name);
  const data = resource + entries(name.offset)[0].offset;
  const start = fileOffset(exe.readUInt32LE(data));
  return exe.subarray(start, start + exe.readUInt32LE(data + 4));
}
const group = readIconResource(14);
assert.equal(group.readUInt16LE(4), ico.readUInt16LE(4));
const sizes = [];
for (let i = 0; i < ico.readUInt16LE(4); i++) {
  const header = 6 + 16 * i;
  const record = 6 + 14 * i;
  assert.deepEqual(group.subarray(record, record + 12), ico.subarray(header, header + 12));
  const offset = ico.readUInt32LE(header + 12);
  const length = ico.readUInt32LE(header + 8);
  assert.deepEqual(readIconResource(3, group.readUInt16LE(record + 12)), ico.subarray(offset, offset + length));
  sizes.push(ico[header] || 256);
}
console.log(`Embedded EXE icon bytes match all ${sizes.length} ICO frames (${sizes.join(', ')} px).`);
