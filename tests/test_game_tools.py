import shutil
import subprocess
import unittest
from pathlib import Path


class GameToolsTests(unittest.TestCase):
    @unittest.skipUnless(shutil.which('node'), 'Node.js required for JS unit tests')
    def test_runtime(self):
        subprocess.run(['node', Path(__file__).with_name('game-tools.test.js')], check=True)
