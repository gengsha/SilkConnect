"""Inventory quest asset metadata from the local Steam build (no localization data)."""

import argparse
from pathlib import Path

from silksong_assets import DEFAULT_GAME_PATH, open_scene_bundle


QUEST_CLASSES = {"Quest", "MainQuest", "SubQuest"}
SOURCE_BUNDLES = {"quests.bundle", "mainquests.bundle"}


def asset_tables(game_path):
    root = game_path / "Hollow Knight Silksong_Data/StreamingAssets/aa/StandaloneWindows64"
    data = root / "dataassets_assets_assets/dataassets"
    return [*sorted(root.glob("*_monoscripts.bundle")),
            *sorted((data / "questsystem").glob("*.bundle")),
            *sorted((data / "collectables").glob("*.bundle")),
            *sorted((data / "tools").glob("*.bundle"))]


def describe_pointer(pointer, owner):
    from UnityPy.classes import PPtr

    if not pointer or not pointer["m_PathID"]:
        return None
    path_id = pointer["m_PathID"]
    file_id = pointer["m_FileID"]
    link = {"pathId": str(path_id)}
    try:
        link["file"] = (owner.assets_file.externals[file_id - 1].path.rsplit("/", 1)[-1]
                        if file_id else owner.assets_file.name)
        target = PPtr(m_FileID=file_id, m_PathID=path_id, assetsfile=owner.assets_file).deref()
        if target.peek_name():
            link["asset"] = target.peek_name()
    except (FileNotFoundError, KeyError, IndexError, ValueError):
        pass
    return link


def quest_record(owner, quest_class, bundle):
    data = owner.read_typetree()
    name = data["m_Name"]
    record = {"asset": name, "kind": quest_class, "bundle": bundle, "pathId": str(owner.path_id)}
    for key in ("linkedBool", "seenBool", "queueAutoSaveOnGet", "queueSaveGame", "targetCount",
                "consumeTargetIfApplicable", "canTurnInAtBoard", "rewardCount", "rewardCountAct3",
                "subQuestsRequired"):
        if key in data:
            record[key] = data[key]
    for key in ("targetCounter", "rewardItem", "questType", "previousQuestStep", "nextSubQuest"):
        if data.get(key):
            record[key] = describe_pointer(data[key], owner)
    for key in ("requiredCompleteQuests", "requiredUnlockedTools", "requiredCompleteTotalGroups",
                "markCompleted", "cancelIfIncomplete", "hideIfComplete", "subQuests"):
        if key in data:
            record[key] = [describe_pointer(item, owner) for item in data[key]]
    for key in ("playerDataTest", "persistentBoolTests", "getTargetCondition"):
        if key in data:
            record[key] = data[key]
    for key in ("targets", "altTargets"):
        if key in data:
            record[key] = [{"count": item.get("Count"), "counter": describe_pointer(item.get("Counter"), owner),
                            "alternateCondition": item.get("AltTest")} for item in data[key]]
    return record


def load(game_path):
    quests = []
    with open_scene_bundle("Library_03", game_path) as (environment, unity_version):
        for path in asset_tables(game_path):
            bundle = environment.load_file(str(path))
            if path.name not in SOURCE_BUNDLES:
                continue
            # Hold object handles until every dependency is loaded.
            quests.extend((path.name, obj) for f in bundle.files.values() if hasattr(f, "objects")
                          for obj in f.objects.values() if obj.type.name == "MonoBehaviour")
        records = []
        for bundle, obj in quests:
            quest_class = obj.read().m_Script.read().m_ClassName
            if quest_class in QUEST_CLASSES:
                records.append(quest_record(obj, quest_class, bundle))
    return unity_version, sorted(records, key=lambda row: (row["kind"], row["asset"]))


def label(link):
    return (link.get("asset") or f"`{link.get('file', '?')}#{link['pathId']}`") if link else "—"


def render_markdown(version, records):
    lines = ["# 丝之歌任务资产清单", "", f"从本机游戏资产枚举。Unity `{version}`。", "",
             "名称和对象 ID 用于定位。前置列列出资产引用，独立的布尔条件和目标详情可用 JSON 模式复核。",
             "任务的接取地点、原生交付、失败重接和场景副作用需要逐个核对。静态资产行的验收状态均为待验证。", ""]
    for kind in ("Quest", "MainQuest", "SubQuest"):
        rows = [row for row in records if row["kind"] == kind]
        lines.extend([f"## {kind}（{len(rows)} 项）", "",
                      "| 任务资产 | 对象 ID | 前置引用 | 目标 | 资产奖励 | 交付耗材 |",
                      "| --- | --- | --- | --- | --- | --- |"])
        for row in rows:
            prior = [label(row.get("previousQuestStep"))] if row.get("previousQuestStep") else []
            for key in ("requiredCompleteQuests", "requiredUnlockedTools", "requiredCompleteTotalGroups"):
                prior.extend(label(link) for link in row.get(key, []))
            targets = [f"{label(t['counter'])} × {t['count']}" for t in row.get("targets", []) if t["counter"]]
            if row.get("targetCounter"):
                targets.insert(0, f"{label(row['targetCounter'])} × {row['targetCount']}")
            if row.get("linkedBool"):
                targets.append(f"`{row['linkedBool']}`")
            if row.get("subQuests"):
                targets.extend(label(link) for link in row["subQuests"])
            reward = "—"
            if row.get("rewardItem"):
                reward = f"{label(row['rewardItem'])} × {row.get('rewardCount', 0)}"
                if row.get("rewardCountAct3", 0):
                    reward += f"（第三幕 {row['rewardCountAct3']}）"
            consumes = {0: "否", 1: "是"}.get(row.get("consumeTargetIfApplicable"), "—")
            columns = (row["asset"], f"`{row['pathId']}`", ", ".join(prior) or "—",
                       ", ".join(targets) or "—", reward, consumes)
            lines.append("| " + " | ".join(col.replace("|", r"\|") for col in columns) + " |")
        lines.append("")
    return "\n".join(lines)


def main():
    import json
    import os
    import sys

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game-path", type=Path, default=Path(os.environ.get("SILKSONG_PATH") or DEFAULT_GAME_PATH))
    parser.add_argument("--format", choices=("markdown", "json"), default="markdown")
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    version, records = load(args.game_path)
    if args.format == "markdown":
        text = render_markdown(version, records)
    else:
        text = json.dumps({"unityVersion": version, "quests": records}, ensure_ascii=False, indent=2) + "\n"
    if args.output:
        args.output.write_text(text, encoding="utf-8", newline="\n")
    else:
        sys.stdout.reconfigure(encoding="utf-8")
        print(text, end="")


if __name__ == "__main__":
    main()
