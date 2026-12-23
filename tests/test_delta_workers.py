import shutil
import subprocess
import unittest
from pathlib import Path


class DeltaWorkerTests(unittest.TestCase):
    @unittest.skipUnless(shutil.which('node'), 'Node.js required for JS unit tests')
    def test_runtime(self):
        subprocess.run(['node', Path(__file__).with_name('delta-workers.test.js')], check=True)
