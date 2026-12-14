"""Đọc lại ma trận QR do windows/Qr.cs tạo, viết độc lập theo chuẩn ISO 18004.
Kiểm tra: hoa văn cố định, thông tin định dạng (BCH), hội chứng Reed-Solomon bằng 0, giải ra đúng nội dung.
Dùng: python qr-check.py <file ma trận 0/1> <nội dung mong đợi>"""
import sys

rows = open(sys.argv[1]).read().split()
size = len(rows)
m = lambda x, y: rows[y][x] == '1'
version = (size - 17) // 4
assert 1 <= version <= 5 and size == 17 + 4 * version

# Ba ô định vị 7x7 và đường định thời
for ox, oy in ((0, 0), (size - 7, 0), (0, size - 7)):
    for dx in range(7):
        for dy in range(7):
            ring = max(abs(dx - 3), abs(dy - 3))
            assert m(ox + dx, oy + dy) == (ring != 2), 'finder'
for i in range(8, size - 8):
    assert m(i, 6) == (i % 2 == 0) and m(6, i) == (i % 2 == 0), 'timing'

# Thông tin định dạng: hai bản giống nhau, BCH đúng
first = [(8, 0), (8, 1), (8, 2), (8, 3), (8, 4), (8, 5), (8, 7), (8, 8), (7, 8),
         (5, 8), (4, 8), (3, 8), (2, 8), (1, 8), (0, 8)]
second = [(size - 1 - i, 8) for i in range(8)] + [(8, size - 15 + i) for i in range(8, 15)]
read = lambda cells: sum(m(x, y) << i for i, (x, y) in enumerate(cells))
assert read(first) == read(second), 'format copies'
value = read(first) ^ 0x5412
rest = value
for bit in range(14, 9, -1):
    if rest >> bit & 1:
        rest ^= 0x537 << (bit - 10)
assert rest == 0, 'format BCH'
level, mask = value >> 13, value >> 10 & 7
assert level == 1 and mask == 0, 'level L, mask 0'

def reserved(x, y):
    if x == 6 or y == 6:
        return True
    if (x < 9 and y < 9) or (x >= size - 8 and y < 9) or (x < 9 and y >= size - 8):
        return True
    return version > 1 and abs(x - (size - 7)) <= 2 and abs(y - (size - 7)) <= 2

bits, upward, x = [], True, size - 1
while x > 0:
    if x == 6:
        x -= 1
    for y in (range(size - 1, -1, -1) if upward else range(size)):
        for cx in (x, x - 1):
            if not reserved(cx, y):
                bits.append(m(cx, y) ^ ((cx + y) % 2 == 0))
    upward = not upward
    x -= 2

data_words, ecc_words = [(19, 7), (34, 10), (55, 15), (80, 20), (108, 26)][version - 1]
total = data_words + ecc_words
assert len(bits) >= total * 8, 'capacity'
words = [int(''.join('1' if b else '0' for b in bits[i * 8:i * 8 + 8]), 2) for i in range(total)]

exp, p = [], 1
for _ in range(510):
    exp.append(p)
    p <<= 1
    if p & 256:
        p ^= 0x11D
log = {exp[i]: i for i in range(255)}
mul = lambda a, b: 0 if not a or not b else exp[log[a] + log[b]]
for i in range(ecc_words):
    s = 0
    for w in words:
        s = mul(s, exp[i]) ^ w
    assert s == 0, 'Reed-Solomon syndrome %d' % i

stream = ''.join(format(w, '08b') for w in words[:data_words])
assert stream[:4] == '0100', 'byte mode'
length = int(stream[4:12], 2)
text = bytes(int(stream[12 + 8 * i:20 + 8 * i], 2) for i in range(length)).decode('utf-8')
assert text == sys.argv[2], 'content: ' + text
print('OK v%d %d byte' % (version, length))
