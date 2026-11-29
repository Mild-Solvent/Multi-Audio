import struct, zlib

def png(sz):
    rows = []
    for y in range(sz):
        row = b'\x00'
        for x in range(sz):
            c = sz / 2
            r = ((x - c + .5) ** 2 + (y - c + .5) ** 2) ** .5
            if r < sz * 0.47:
                col = (0x2b, 0x8a, 0xff, 255) if x < c else (0x3d, 0xdc, 0x84, 255)
                if abs(r - sz * 0.28) < sz * 0.06 and y < sz * 0.55:
                    col = (255, 255, 255, 255)
                if (abs(x - sz * 0.24) < sz * 0.08 or abs(x - sz * 0.76) < sz * 0.08) and sz * 0.45 < y < sz * 0.75:
                    col = (255, 255, 255, 255)
            else:
                col = (0, 0, 0, 0)
            row += bytes(col)
        rows.append(row)
    def ch(t, d):
        return struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)
    return (b'\x89PNG\r\n\x1a\n' + ch(b'IHDR', struct.pack('>IIBBBBB', sz, sz, 8, 6, 0, 0, 0))
            + ch(b'IDAT', zlib.compress(b''.join(rows))) + ch(b'IEND', b''))

sizes = (16, 32, 48, 256)
imgs = [png(s) for s in sizes]
off = 6 + 16 * len(imgs)
ents = b''
for s, i in zip(sizes, imgs):
    ents += struct.pack('<BBBBHHII', s % 256, s % 256, 0, 0, 1, 32, len(i), off)
    off += len(i)
open('app.ico', 'wb').write(struct.pack('<HHH', 0, 1, len(imgs)) + ents + b''.join(imgs))
open('icon.png', 'wb').write(imgs[-1])
