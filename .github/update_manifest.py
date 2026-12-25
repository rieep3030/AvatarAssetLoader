"""GitHub Releases の全ページからアプリ用の更新情報を作る。"""
import json
import re
import sys

NUMBER = r"(0|[1-9][0-9]{0,5})"
TAG = re.compile(rf"v{NUMBER}\.{NUMBER}\.{NUMBER}(?:-(alpha|beta|pre|rc)\.{NUMBER})?")


def order(tag):
    major, minor, patch, label, number = TAG.fullmatch(tag).groups()
    return int(major), int(minor), int(patch), label or "stable", int(number or 0)


def file_info(asset):
    digest = asset.get("digest") or ""
    if not re.fullmatch(r"sha256:[a-f0-9]{64}", digest):
        raise ValueError(f"SHA-256が不正です: {asset['name']}")
    return {"url": asset["browser_download_url"], "sha256": digest[7:]}


def newest(releases):
    if not releases:
        return None
    release = max(releases, key=lambda r: order(r["tag_name"]))
    tag = release["tag_name"]
    prefix = f"AvatarAssetLoader-{tag}-"
    assets = release["assets"]
    full, = [a for a in assets if a["name"] == prefix + "setup-offline.exe"]
    entry = {"version": tag[1:], **file_info(full), "update": None}
    for asset in assets:
        if asset["name"].startswith(prefix + "update-"):
            match = re.fullmatch(re.escape(prefix) + r"update-([0-9a-f]{16})\.exe", asset["name"])
            if not match or entry["update"]:
                raise ValueError(f"更新ファイルが不正です: {tag}")
            entry["update"] = {"base": match[1], **file_info(asset)}
    return entry


def manifest(pages, candidate=None):
    channels = {"stable": [], "pre": []}
    for page in pages:
        for release in page:
            tag = release["tag_name"]
            if release["draft"] or not TAG.fullmatch(tag):
                continue
            if release["prerelease"] != ("-" in tag):
                raise ValueError(f"タグとプレリリース設定が一致しません: {tag}")
            channels["pre" if release["prerelease"] else "stable"].append(release)
    if candidate:
        version = order(candidate)
        # 次のpre版を公開した後でも、正式版の修正は出せるようにする
        rivals = channels["stable"] + (channels["pre"] if "-" in candidate else [])
        if any(order(r["tag_name"]) >= version for r in rivals):
            raise ValueError("公開済みの最新版より大きい番号を指定してください")
        return
    return {name: newest(items) for name, items in channels.items()}


if __name__ == "__main__":
    result = manifest(json.load(sys.stdin), *sys.argv[1:])
    if result is not None:
        print(json.dumps(result, indent=2))
