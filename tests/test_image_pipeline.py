from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'app/rpg'))
import image_pipeline as pipeline


class MemoryImages(pipeline.ImageAdapter):
    def __init__(self):
        self.raw = bytes([12, 34, 56, 0]) * 64 * 64
        self.outputs = {}

    def decode(self, path):
        return pipeline.Frame((64, 64), self.raw, path)

    def prepare(self, path, base, record):
        return (1 if path == 'tiny' else 4096), (base, record['metadata'])

    def write(self, path, payload):
        self.outputs[path] = payload
        return self.outputs[path]


class PipelineTests(unittest.TestCase):
    def test_independent_adapter(self):
        adapter = MemoryImages()
        copied = []
        with ThreadPoolExecutor(2) as pool:
            result = pipeline.run(['a', 'tiny', 'b'], pool, 2, 3, {}, adapter, copied.append, False)
        self.assertEqual(result, ([('a', 'b')], {'b'}, {}))
        self.assertEqual(copied, ['a', 'tiny'])
        self.assertEqual(pipeline.codec.decode(adapter.raw, adapter.outputs['b'], 64, 64), adapter.raw)

    def test_eviction_invalidates_digest(self):
        adapter = MemoryImages()
        cache = pipeline.ReferenceCache(adapter.decode, len(adapter.raw))
        old = cache.get('a').digest
        cache.get('b')
        adapter.raw = bytes(len(adapter.raw))
        self.assertNotEqual(cache.get('a').digest, old)
        self.assertEqual(cache.used, len(adapter.raw))

    def test_window_does_not_consume_entire_source(self):
        items = iter(range(100))
        with ThreadPoolExecutor(2) as pool:
            results = pipeline.ordered_map(pool, str, items, 4)
            self.assertEqual(next(results), '0')
            self.assertEqual(next(items), 4)
