"""50 distinct 8K grayscale scans with RGB strips (~2 GB)."""
import random
import sys

rng = random.Random(50)
offsets = [0]
with open(sys.argv[1], 'xb') as f:
    def obj(data):
        offsets.append(f.tell())
        f.write(b'%d 0 obj\n' % (len(offsets)-1) + data + b'\nendobj\n')

    def stream(meta, data):
        obj(b'<<' + meta + b'/Length %d>>\nstream\n' % len(data) + data + b'\nendstream')

    f.write(b'%PDF-1.6\n')
    obj(b'<</Type/Catalog/Pages 2 0 R>>')
    obj(b'<</Type/Pages/Count 50/Kids[' + b' '.join(b'%d 0 R' % (4+4*i) for i in range(50)) + b']>>')
    obj(b'<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>')
    for i in range(50):
        n = len(offsets)
        obj(b'<</Type/Page/Parent 2 0 R/MediaBox[0 0 960 540]/Resources<</Font<</F 3 0 R>>/XObject<</A %d 0 R/B %d 0 R>>>>/Contents %d 0 R>>' % (n+2,n+3,n+1))
        stream(b'', b'q 960 0 0 540 0 0 cm /A Do Q q 960 0 0 36 0 0 cm /B Do Q 1 g 340 190 280 160 re f 0 g BT /F 112 Tf 410 230 Td (%d) Tj /F 6 Tf 0 -25 Td (Fine detail 0123456789) Tj ET' % (i+1))
        for h, channels, color in [(4320,1,b'Gray'),(288,3,b'RGB')]:
            stream(b'/Type/XObject/Subtype/Image/Width 7680/Height %d/ColorSpace/Device%s/BitsPerComponent 8' % (h,color), rng.randbytes(7680*h*channels))
    pos = f.tell()
    f.write(b'xref\n0 %d\n0000000000 65535 f \n' % len(offsets))
    for offset in offsets[1:]:
        f.write(b'%010d 00000 n \n' % offset)
    f.write(b'trailer\n<</Size %d/Root 1 0 R>>\nstartxref\n%d\n%%%%EOF\n' % (len(offsets),pos))
