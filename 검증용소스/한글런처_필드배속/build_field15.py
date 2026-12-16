"""Build field15w_patch.json: speed state 2 + game mode 2 (field) or 4 (world map) -> shared clock x1.5 instead of x2.
Everything else unchanged (state 1 x1, state 3 x3, state 2 outside field x2).

Original at FFVII.exe+0x4B439:
  84c0            test al,al
  740b            je   +0x4B448          ; boost not allowed -> no multiply
  4863055c576e01  movsxd rax,[state]
  480fafd8        imul rbx,rax           ; +0x4B444
  ...             +0x4B448 mov rdx,[clock] ...
Hook: jmp cave (+6 nop) over the first 11 bytes. Cave rejoins at +0x4B448 with rax = state as before.
1.5x keeps the odd remainder in a 64-bit accumulator so no time is lost: t = 3*d + acc; d' = t>>1; acc = t&1.
"""
import json, struct, sys, os
from pathlib import Path

STATE, MODE, JOIN = 0x1730BA0, 0x208F544, 0x4B448
HOOK = 0x4B439
code = bytearray(); relocs = []

def emit(b): code.extend(b)
def rip(prefix, target, imm=b''):
    off = len(code) + len(prefix)
    emit(prefix + b'\0\0\0\0' + imm)
    r = {"offset": off, "next_offset": len(code)}
    if target == 'acc': r["cave_offset"] = 0x1000
    else: r["target_rva"] = target
    relocs.append(r)

emit(b'\x84\xC0')                       # 0  test al,al
emit(b'\x74\x49')                       # 2  je skip(77)
rip(b'\x48\x63\x05', STATE)             # 4  movsxd rax,[state]
emit(b'\x83\xF8\x02')                   # 11 cmp eax,2
emit(b'\x75\x39')                       # 14 jne normal(73)
rip(b'\x83\x3D', MODE, b'\x02')         # 16 cmp dword [mode],2   (field)
emit(b'\x74\x09')                       # 23 je calc(34)
rip(b'\x83\x3D', MODE, b'\x04')         # 25 cmp dword [mode],4   (world map)
emit(b'\x75\x27')                       # 32 jne normal(73)
emit(b'\x48\x8D\x1C\x5B')               # 25 lea rbx,[rbx+rbx*2]
rip(b'\x48\x03\x1D', 'acc')             # 29 add rbx,[acc]
emit(b'\x48\x89\xD8')                   # 36 mov rax,rbx
emit(b'\x83\xE0\x01')                   # 39 and eax,1
rip(b'\x48\x89\x05', 'acc')             # 42 mov [acc],rax
emit(b'\x48\xD1\xFB')                   # 49 sar rbx,1
rip(b'\x48\x63\x05', STATE)             # 52 movsxd rax,[state]  (restore rax = state)
rip(b'\xE9', JOIN)                      # 59 jmp +0x4B448
assert len(code) == 73
emit(b'\x48\x0F\xAF\xD8')               # 64 normal: imul rbx,rax
assert len(code) == 77
rip(b'\xE9', JOIN)                      # 68 skip: jmp +0x4B448

doc = {
    "format": 1, "image_size": 34775040, "target": "FFVII.exe",
    "cave": {"size": 8192, "data_offset": 4096, "code_hex": code.hex(), "relocs": relocs},
    "patches": [{
        "id": "field15_clock", "rva": HOOK, "expected": "84c0740b4863055c576e01",
        "replacement": "e900000000909090909090", "entry_offset": 0,
        "note": "배속 상태 2이면서 게임 모드 2(필드) 또는 4(월드맵)일 때 공용 시계 배율을 2 대신 1.5로 한다. 나머지는 원래대로."}],
    "anchors": [
        {"rva": 0x4B434, "expected": "e8e7ce5201"},
        {"rva": 0x4B444, "expected": "480fafd8488b1541e2fe014803d348"}],
}
out = Path(__file__).resolve().parent.parent / 'field15w_patch.json'
out.write_text(json.dumps(doc, ensure_ascii=False, indent=2), encoding='utf-8')
print('wrote', out, 'code', len(code), 'bytes')

# disassemble at a sample placement to check boundaries and targets
from capstone import Cs, CS_ARCH_X86, CS_MODE_64
base, cave = 0x140000000, 0x13F000000
c = bytearray(code)
for r in relocs:
    tgt = base + r["target_rva"] if "target_rva" in r else cave + r["cave_offset"]
    c[r["offset"]:r["offset"] + 4] = struct.pack('<i', tgt - (cave + r["next_offset"]))
names = {base + STATE: 'state', base + MODE: 'mode', base + JOIN: 'game+0x4B448', cave + 0x1000: 'acc'}
for i in Cs(CS_ARCH_X86, CS_MODE_64).disasm(bytes(c), cave):
    note = ''
    for a, n in names.items():
        if hex(a) in i.op_str: note = '  ; ' + n
    print('%3d  %-16s %s %s%s' % (i.address - cave, i.bytes.hex(), i.mnemonic, i.op_str, note))
