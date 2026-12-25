import unittest

from update_manifest import manifest


def release(tag):
    return dict(tag_name=tag, draft=False, prerelease="-" in tag, assets=[
        dict(name=f"AvatarAssetLoader-{tag}-{suffix}.exe", digest="sha256:" + "a" * 64,
             browser_download_url="https://example.org/" + suffix)
        for suffix in ["setup-offline", "update-0123456789abcdef"]
    ])


class ManifestTests(unittest.TestCase):
    def test_channels_and_order(self):
        pages = [[release("v0.9.0"), release("v1.0.0-pre.2")],
                 [release("v0.10.0"), release("v1.0.0-pre.10")]]
        result = manifest(pages)
        self.assertEqual(result["stable"]["version"], "0.10.0")
        self.assertEqual(result["pre"]["version"], "1.0.0-pre.10")
        self.assertEqual(result["pre"]["update"]["base"], "0123456789abcdef")
        manifest(pages, "v1.0.0")
        with self.assertRaises(ValueError):
            manifest(pages, "v1.0.0-pre.3")
        manifest(pages, "v0.10.1")
        with self.assertRaises(ValueError):
            manifest(pages, "v0.10.0")

    def test_withdrawn(self):
        self.assertEqual(manifest([[dict(release("v1.0.0"), draft=True)]]),
                         {"stable": None, "pre": None})

    def test_digest(self):
        for i in [0, 1]:
            item = release("v1.0.0")
            item["assets"][i]["digest"] = None
            with self.assertRaises(ValueError):
                manifest([[item]])
