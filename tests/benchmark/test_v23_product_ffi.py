"""Closed export policy for the built product; tiny inert PE table, never loaded."""
import importlib.util
import struct
import unittest
from pathlib import Path


spec = importlib.util.spec_from_file_location('verifier', Path(__file__).resolve().parents[2] / 'setup' / 'verify_product_ffi.py')
verifier = importlib.util.module_from_spec(spec)
spec.loader.exec_module(verifier)


def image(names, ordinal_only=False, forwarded=False):
    data = bytearray(3072)
    def write(fmt, pos, *values):
        struct.pack_into('<'+fmt, data, pos, *values)
    pe=64; opt=88
    data[:2]=b'MZ'; write('I',60,pe); data[pe:pe+4]=b'PE\x00\x00'
    write('HHIIIHH',pe+4,0x8664,2,0,0,0,240,0x2000)
    write('H',opt,0x20b); write('III',opt+108,1,0x1000,0x700)
    write('IIII',opt+240+8,2048,0x1000,2048,512)
    write('IIII',opt+280+8,512,0x2000,512,2560)
    def off(v): return v-0x1000+512
    funcs, strings, ords, text=0x1040,0x1100,0x1180,0x1200
    write('IIIII',off(0x1000)+20,len(names)+ordinal_only,len(names),funcs,strings,ords)
    for i,name in enumerate(names):
        raw=name.encode('ascii')+b'\0'
        write('I',off(funcs)+4*i,0x1500 if forwarded else 0x2000+i)
        write('I',off(strings)+4*i,text); write('H',off(ords)+2*i,i)
        data[off(text):off(text)+len(raw)]=raw; text+=len(raw)
    return bytes(data)


class ProductExports(unittest.TestCase):
    def setUp(self): self.names=sorted(verifier.EXPECTED)

    def test_exact_product(self): verifier.verify(image(self.names))

    def test_extra_lab_export(self):
        with self.assertRaises(ValueError):
            verifier.verify(image(self.names+['nexora_owned_lab_fixture_v1']))

    def test_changed_name_same_count(self):
        with self.assertRaises(ValueError):
            verifier.verify(image(self.names[:-1]+['not_a_product_entry']))

    def test_ordinal_only_not_a_match(self):
        with self.assertRaises(ValueError):
            verifier.verify(image(self.names,ordinal_only=True))

    def test_forwarded_not_direct(self):
        with self.assertRaises(ValueError):
            verifier.verify(image(self.names,forwarded=True))

    def test_duplicate_not_a_match(self):
        with self.assertRaises(ValueError):
            verifier.verify(image(self.names[:-1]+[self.names[0]]))

    def test_truncated_input(self):
        with self.assertRaises(ValueError):
            verifier.verify(image(self.names)[:256])


if __name__ == '__main__': unittest.main()
