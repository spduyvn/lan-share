"""Giả lập ảnh camera chụp mã QR trên màn hình: xoay, nghiêng, mờ, nhiễu, sáng không đều, chấm bẩn.
Dùng: python qr-images.py <thư mục có qrN.txt> <danh sách qrN<TAB>nội dung>"""
import math
import random
import sys
from PIL import Image, ImageDraw, ImageFilter

folder = sys.argv[1]
random.seed(7)
W, H = 1280, 720


def render(path, angle, tilt, scale, blur, noise, shade, spots):
    rows = open(path).read().split()
    n = len(rows)
    cell = 16
    code = Image.new('L', ((n + 8) * cell, (n + 8) * cell), 235)
    draw = ImageDraw.Draw(code)
    for y in range(n):
        for x in range(n):
            if rows[y][x] == '1':
                draw.rectangle([(x + 4) * cell, (y + 4) * cell, (x + 5) * cell - 1, (y + 5) * cell - 1], fill=30)
    for _ in range(spots):  # loá / bụi che vài ô
        x, y = random.randrange(4, n + 4), random.randrange(12, n - 4)
        draw.rectangle([x * cell, y * cell, (x + 1) * cell, (y + 1) * cell], fill=random.choice((20, 240)))
    side = int(min(W, H) * scale)
    code = code.resize((side, side), Image.BICUBIC)
    # bốn góc đích sau khi xoay và bóp một cạnh
    c, s = math.cos(math.radians(angle)), math.sin(math.radians(angle))
    half = side / 2
    corners = []
    for px, py in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
        k = 1 - tilt if py < 0 else 1
        x, y = px * half * k, py * half
        corners.append((W / 2 + x * c - y * s, H / 2 + x * s + y * c))
    source = [(0, 0), (side, 0), (side, side), (0, side)]
    matrix = []
    for (u, v), (x, y) in zip(source, corners):
        matrix.append([x, y, 1, 0, 0, 0, -u * x, -u * y, u])
        matrix.append([0, 0, 0, x, y, 1, -v * x, -v * y, v])
    for col in range(8):
        pivot = max(range(col, 8), key=lambda r: abs(matrix[r][col]))
        matrix[col], matrix[pivot] = matrix[pivot], matrix[col]
        for r in range(8):
            if r != col:
                f = matrix[r][col] / matrix[col][col]
                matrix[r] = [a - f * b for a, b in zip(matrix[r], matrix[col])]
    coeffs = [matrix[i][8] / matrix[i][i] for i in range(8)]
    image = code.transform((W, H), Image.PERSPECTIVE, coeffs, Image.BICUBIC, fillcolor=90)
    image = image.filter(ImageFilter.GaussianBlur(blur))
    pixels = bytearray(image.tobytes())
    for i in range(len(pixels)):
        x = i % W
        v = pixels[i] * (1 - shade * x / W) + random.gauss(0, noise)
        pixels[i] = max(0, min(255, int(v)))
    return bytes(pixels)


cases = [  # góc, nghiêng, cỡ, mờ, nhiễu, tối dần, chấm bẩn
    (0, 0, .7, 0, 0, 0, 0), (12, .05, .6, 1, 6, .2, 0), (-37, .12, .65, 1, 8, .3, 0), (90, .08, .55, 1.2, 8, .4, 0),
    (180, .1, .5, .8, 10, .3, 1), (205, .15, .75, 1.5, 10, .5, 2), (8, .2, .8, 1, 8, .35, 0), (45, 0, .4, .8, 6, .2, 0),
]
with open(folder + '/cases.txt', 'w', encoding='utf-8') as out:
    for line in open(sys.argv[2], encoding='utf-8-sig').read().splitlines():
        name, text = line.split('\t')
        for i, case in enumerate(cases):
            file = '%s/%s-%d.gray' % (folder, name, i)
            open(file, 'wb').write(render('%s/%s.txt' % (folder, name), *case))
            out.write('%s\t%s\n' % (file, text))
