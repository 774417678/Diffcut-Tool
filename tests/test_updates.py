from pathlib import Path
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[1]
CSC = Path('C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe')


@unittest.skipUnless(CSC.is_file(), 'Requires Windows .NET Framework 4.8')
class UpdateTests(unittest.TestCase):
    def test_patch_client_offline(self):
        with tempfile.TemporaryDirectory() as tmp:
            exe = Path(tmp) / 'PatchTests.exe'
            subprocess.run([CSC, '/nologo', '/codepage:65001', '/r:System.Net.Http.dll',
                            '/r:System.Web.Extensions.dll', '/out:' + str(exe), '/main:PatchTests',
                            *sorted(ROOT.glob('*.cs')), ROOT / 'tests' / 'PatchTests.cs'], cwd=ROOT, check=True)
            subprocess.run([exe], timeout=15, check=True)

    def test_release_checks_offline(self):
        with tempfile.TemporaryDirectory() as tmp:
            exe = Path(tmp) / 'UpdateTests.exe'
            subprocess.run([CSC, '/nologo', '/codepage:65001', '/r:System.Net.Http.dll',
                            '/r:System.Web.Extensions.dll', '/out:' + str(exe),
                            'UpdateCheck.cs', ROOT / 'tests' / 'UpdateTests.cs'], cwd=ROOT, check=True)
            subprocess.run([exe], timeout=15, check=True)
