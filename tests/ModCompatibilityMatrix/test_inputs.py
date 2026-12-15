"""Only synthetic data. Files are created under the caller's temporary directory."""
import hashlib
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
import zipfile

from inputs import verify_package, verify_batches


class Inputs(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.base = Path(temp.name).resolve()
        self.entry = dict(Key="b"*32, UniqueID="Example.Demo")
        self.pkg = self.base/"0000"/"ModLibrary"/"Packages"/self.entry["Key"]
        self.pkg.mkdir(parents=True)
        self.archive = self.base/"0000"/"case.zip"
        with zipfile.ZipFile(self.archive,"w") as z:
            for name,data in (("manifest.json",b"{}"),("fake.bin",b"abc")):
                (self.pkg/name).write_bytes(data)
                z.writestr("desktop/Mods/Case/"+name,data)
        self.row = dict(n=0,entry=self.entry,digest=hashlib.sha256(self.archive.read_bytes()).hexdigest())

    def validate(self):
        return verify_package(self.row,self.base,self.pkg)

    def test_shared_dependency_only_once(self):
        rows=[(self.entry,self.pkg)]
        checked=verify_batches({"example.demo":(self.row,self.base)},{"firstpass":rows,"retryagain":rows})
        self.assertEqual(checked,(1,2))

    def test_same_length_change(self):
        (self.pkg/"fake.bin").write_bytes(b"acb")
        with self.assertRaises(ValueError):
            self.validate()

    def test_added_file(self):
        (self.pkg/"new.txt").write_bytes(b"")
        with self.assertRaises(ValueError):
            self.validate()

    def test_modified_original_zip(self):
        self.archive.write_bytes(b"altered")
        with self.assertRaises(ValueError):
            self.validate()

    def test_reference_rejected(self):
        (self.pkg/"other.bin").symlink_to(self.pkg/"fake.bin")
        with self.assertRaises(ValueError):
            self.validate()


if __name__ == "__main__":
    unittest.main()
