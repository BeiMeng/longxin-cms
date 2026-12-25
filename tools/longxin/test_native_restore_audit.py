"""验证恢复快照允许重排数据库 ID，但不会放过指向错误业务记录的链接。"""
import unittest

from native_restore_audit import compare_legacy, normalize


class RestoreSnapshotTests(unittest.TestCase):
    def snapshot(self, item, target):
        sources = {item: 'product-a', item + 1: 'product-b'}
        catalog = {'product.html': (
            [(str(item), f'product.html#lx-model-{item}', 'A')],
            [(f'lx-model-{item}', 'A', 'a.jpg', [f'contact.html?product={item}#form'])])}
        news = [('A', f'longxin-{target}.html', 'a.jpg', '')]
        return normalize(sources, catalog, news, {})

    def test_reassigned_identifiers_preserve_links(self):
        self.assertEqual(self.snapshot(10, 10), self.snapshot(20, 20))

    def test_different_destination_is_detected(self):
        self.assertNotEqual(self.snapshot(10, 10), self.snapshot(20, 21))

    def test_missing_target_is_rejected(self):
        with self.assertRaises(KeyError):
            self.snapshot(10, 12)

    def legacy(self, link, details):
        return {}, {}, [], {'customer-cases.html': [('A', link, 'a.jpg', [])]}, details

    def test_legacy_case_link_requires_corresponding_body(self):
        initial = self.legacy(None, {})
        link = 'longxin-business-case-a.html'
        restored = self.legacy(link, {'business-case-a': 'A'})
        self.assertEqual(compare_legacy(initial, restored), ['business-case-a'])
        for bodies in ({}, {'business-case-b': 'A'}):
            with self.assertRaises(AssertionError):
                compare_legacy(initial, self.legacy(link, bodies))


if __name__ == '__main__':
    unittest.main()
