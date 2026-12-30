"""Generate disposable PDFs with solid page markers and a 24 MP image."""
import pathlib,sys,zlib
out=pathlib.Path(sys.argv[1])
def make(name,w,h,scan=False):
    pages=[b'1 0 0',b'0 1 0',b'0 0 1',b'1 0 1']
    objects=[b'<</Type/Catalog/Pages 2 0 R>>',b'<</Type/Pages/Count 4/Kids[3 0 R 5 0 R 7 0 R 9 0 R]>>']
    for i,rgb in enumerate(pages):
        objects.append(f'<</Type/Page/Parent 2 0 R/MediaBox[0 0 {w} {h}]/Resources<</XObject<</Scan 11 0 R>>>>/Contents {4+2*i} 0 R>>'.encode())
        data=(f'q {w} 0 0 {h} 0 0 cm /Scan Do Q '.encode() if scan else b'')+rgb+b' rg 40 40 180 250 re f'
        objects.append(b'<</Length %d>>\nstream\n'%len(data)+data+b'\nendstream')
    data=zlib.compress(bytes(range(250))* (96000 if scan else 1))
    objects.append(b'<</Type/XObject/Subtype/Image/Width %d/Height %d/ColorSpace/DeviceGray/BitsPerComponent 8/Filter/FlateDecode/Length %d>>\nstream\n'%((6000,4000,len(data)) if scan else (25,10,len(data)))+data+b'\nendstream')
    body=b'%PDF-1.4\n'
    entries=b'0000000000 65535 f \n'
    for i,obj in enumerate(objects,1):
        entries+=b'%010d 00000 n \n'%len(body)
        body+=b'%d 0 obj\n'%i+obj+b'\nendobj\n'
    (out/(name+'.pdf')).write_bytes(body+b'xref\n0 12\n'+entries+b'trailer\n<</Size 12/Root 1 0 R>>\nstartxref\n%d\n%%%%EOF\n'%len(body))
make('fixture',960,540)
make('portrait',540,960)
make('scan',960,540,True)
(out/'broken.pdf').write_bytes(b'%PDF-1.4\nbroken')
