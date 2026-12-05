#!/usr/bin/env python3
"""STS2 剧本模型查词与校验工具（配合 sts2-scenario-author Skill 使用）。"""

import argparse
import json
import sys
from pathlib import Path

SKILL_DIR = Path(__file__).resolve().parents[1]
REF_DIR = SKILL_DIR / "references"
CATALOG = json.loads((REF_DIR / "catalog.json").read_text(encoding="utf-8"))
SCHEMA = json.loads((REF_DIR / "scenario.schema.json").read_text(encoding="utf-8"))

MUTABLE_ROOM_TYPES = {"monster", "elite", "restsite", "unknown", "shop", "treasure"}
MATCH_ROOM_TYPES = set(SCHEMA["$defs"]["nodeRoomType"]["enum"])
UNKNOWN_OUTCOMES = set(SCHEMA["$defs"]["unknownOutcomeType"]["enum"])
SET_FIELDS = set(SCHEMA["$defs"]["set"]["properties"].keys())
EVENT_RANDOM_FIELDS = set(SCHEMA["$defs"]["eventRandomization"]["properties"].keys())
RELIC_RANDOM_FIELDS = set(SCHEMA["$defs"]["relicRandomization"]["properties"].keys())
TRANSFORM_QUEUE_FIELDS = set(SCHEMA["$defs"]["transformQueues"]["properties"].keys())
TRANSFORM_QUEUE_KEYS = ("character", "colorless", "curse", "status")
VALID_RANDOM_CURSES = set(SCHEMA["$defs"]["validRandomCurse"]["enum"])
VALID_DOLLS = {"DAUGHTER_OF_THE_WIND", "MR_STRUGGLES", "BING_BONG"}
VALID_MUSEUM_EXHIBITS = {"OBSIDIAN_VICE", "THUMBSCREW", "TORMENTOUS_COLLAR"}
VALID_PHILOSOPHER_COLORS = {"IRONCLAD", "SILENT", "DEFECT", "NECROBINDER", "REGENT", "FOOL"}
PHILOSOPHER_TIERS = ("common", "uncommon", "rare")
TINKER_TYPES = {"ATTACK", "SKILL", "POWER"}
TINKER_RIDERS = {"SAPPING", "VIOLENCE", "CHOKING", "ENERGIZED", "WISDOM", "CHAOS", "EXPERTISE", "CURIOUS", "IMPROVEMENT"}
TINKER_RIDERS_BY_TYPE = {
    "ATTACK": {"SAPPING", "VIOLENCE", "CHOKING"},
    "SKILL": {"ENERGIZED", "WISDOM", "CHAOS"},
    "POWER": {"EXPERTISE", "CURIOUS", "IMPROVEMENT"},
}
TRIAL_CASES = {"MERCHANT", "NOBLE", "NONDESCRIPT"}
WHEN_FIELDS = set(SCHEMA["$defs"]["match"]["properties"].keys())
TOP_FIELDS = set(SCHEMA["properties"].keys())


def zh_name(category: str, item_id: str) -> str:
    name_key = "events" if category == "ancients" else category
    return CATALOG["names"].get(name_key, {}).get(item_id.lower(), item_id)


def cmd_search(args: argparse.Namespace) -> int:
    categories = (
        ["cards", "relics", "potions", "events", "ancients", "encounters"]
        if args.category == "all"
        else [args.category]
    )
    query = args.query.strip().lower()
    hits = []
    for cat in categories:
        for item in CATALOG.get(cat, []):
            if cat == "cards" and not args.include_multiplayer and item.get("multiplayer"):
                continue
            if args.pool and item.get("pool") != args.pool and args.pool not in (item.get("pools") or []):
                continue
            if args.rarity and item.get("rarity") != args.rarity:
                continue
            if args.act is not None:
                acts = item.get("acts")
                if acts is not None and args.act not in acts:
                    continue
            name = zh_name(cat, item["id"])
            if not query or query in item["id"].lower() or query in name.lower():
                hits.append((cat, item, name))
    if not hits:
        print("未找到匹配条目。")
        return 1
    for cat, item, name in hits[: args.limit]:
        extra = []
        if item.get("pool"):
            extra.append(f"pool={item['pool']}")
        if item.get("rarity"):
            extra.append(f"rarity={item['rarity']}")
        if item.get("type"):
            extra.append(f"type={item['type']}")
        if item.get("acts") is not None:
            extra.append(f"acts={item['acts']}")
        if item.get("cost") is not None:
            extra.append(f"cost={item['cost']}")
        if item.get("multiplayer"):
            extra.append("multiplayer=true")
        print(f"[{cat}] {name} -> {item['id']} ({', '.join(extra)})")
    if len(hits) > args.limit:
        print(f"... 共 {len(hits)} 条，已显示前 {args.limit} 条，请加过滤条件或 --limit。")
    return 0


def index_catalog():
    idx = {}
    for cat in ["cards", "relics", "potions", "events", "ancients", "encounters"]:
        idx[cat] = {item["id"].upper(): item for item in CATALOG[cat]}
    return idx


def check_catalog_id(cat: str, value: str, field_path: str, idx: dict, errors: list[str], warnings: list[str]):
    key = value.upper()
    if key not in idx[cat]:
        name_key = "events" if cat == "ancients" else cat
        if value.lower() in CATALOG["names"].get(name_key, {}):
            warnings.append(f"{field_path}: '{value}' 不在常规 {cat} 池中，仅见于游戏本地化词表")
        else:
            errors.append(f"{field_path}: 未知 {cat} ID '{value}'")
        return None
    return idx[cat][key]


def validate_relic_randomization_map(raw_map: object, path: str, idx: dict, errors: list[str], warnings: list[str]) -> None:
    if not isinstance(raw_map, dict) or not raw_map:
        errors.append(f"{path}: 必须是非空对象")
        return
    limits = {"relics": (10, "relics"), "cards": (20, "cards"), "potions": (10, "potions"), "curses": (5, "cards")}
    for relic_key, cfg in raw_map.items():
        entry_path = f"{path}.{relic_key}"
        if not isinstance(relic_key, str) or not relic_key.strip():
            errors.append(f"{path}: 遗物键必须是非空字符串")
            continue
        check_catalog_id("relics", relic_key, entry_path, idx, errors, warnings)
        if not isinstance(cfg, dict) or not cfg:
            errors.append(f"{entry_path}: 必须是非空对象")
            continue
        extra = set(cfg.keys()) - RELIC_RANDOM_FIELDS
        if extra:
            errors.append(f"{entry_path}: 存在未定义字段 {sorted(extra)}")
        for field, (max_len, category) in limits.items():
            values = cfg.get(field)
            if values is None:
                continue
            if not isinstance(values, list) or not values or len(values) > max_len:
                errors.append(f"{entry_path}.{field}: 必须是长度 1~{max_len} 的数组")
                continue
            for i, value in enumerate(values):
                if not isinstance(value, str) or not value.strip():
                    errors.append(f"{entry_path}.{field}[{i}]: 必须是非空字符串")
                    continue
                if field == "curses" and value.upper() not in VALID_RANDOM_CURSES:
                    errors.append(f"{entry_path}.curses[{i}]: '{value}' 不在合法随机诅咒池（10 张）中")
                else:
                    check_catalog_id(category, value, f"{entry_path}.{field}[{i}]", idx, errors, warnings)


def validate_transform_queues(raw: object, path: str, idx: dict, errors: list[str], warnings: list[str]) -> None:
    if not isinstance(raw, dict) or not raw:
        errors.append(f"{path}: 必须是非空对象")
        return
    extra = set(raw.keys()) - TRANSFORM_QUEUE_FIELDS
    if extra:
        errors.append(f"{path}: 存在未定义字段 {sorted(extra)}")
    include_combat = raw.get("includeCombat", False)
    if "includeCombat" in raw and not isinstance(raw["includeCombat"], bool):
        errors.append(f"{path}.includeCombat: 必须是布尔值")
        include_combat = False
    has_non_empty_queue = False
    for key in TRANSFORM_QUEUE_KEYS:
        if key not in raw:
            continue
        arr = raw[key]
        if not isinstance(arr, list) or not (1 <= len(arr) <= 50):
            errors.append(f"{path}.{key}: 必须是长度 1~50 的数组")
            continue
        has_non_empty_queue = True
        for i, item in enumerate(arr):
            if item is None:
                continue
            if not isinstance(item, str) or not item.strip():
                errors.append(f"{path}.{key}[{i}]: 必须是 null 或非空卡牌 ID")
            else:
                check_catalog_id("cards", item, f"{path}.{key}[{i}]", idx, errors, warnings)
    if not has_non_empty_queue and not include_combat:
        errors.append(f"{path}: 至少需要配置一个非空变化队列，或启用 includeCombat")


def validate_step(step: dict, path: str, idx: dict, errors: list[str], warnings: list[str]) -> None:
    if not isinstance(step, dict):
        errors.append(f"{path}: step 必须是对象")
        return
    missing = [req for req in ("id", "when", "set") if req not in step]
    for req in missing:
        errors.append(f"{path}: 缺少必选字段 '{req}'")
    if missing:
        return
    w = step["when"]
    s = step["set"]
    if not isinstance(w, dict) or not isinstance(s, dict):
        errors.append(f"{path}: when 与 set 必须是对象")
        return

    extra_w = set(w.keys()) - WHEN_FIELDS
    if extra_w:
        errors.append(f"{path}.when: 存在未定义字段 {sorted(extra_w)}")
    extra_s = set(s.keys()) - SET_FIELDS
    if extra_s:
        errors.append(f"{path}.set: 存在未定义字段 {sorted(extra_s)}")
    if not s:
        errors.append(f"{path}.set: 至少需要包含一个覆写字段")

    orig_rt = w.get("roomType")
    if orig_rt is not None and orig_rt not in MATCH_ROOM_TYPES:
        errors.append(f"{path}.when.roomType: 非法值 '{orig_rt}'")

    target_rt = s.get("roomType")
    if target_rt is not None:
        if target_rt not in MUTABLE_ROOM_TYPES:
            errors.append(f"{path}.set.roomType: 非法改型目标 '{target_rt}'（禁止改型为 ancient/boss）")
        if orig_rt in {"ancient", "boss"}:
            errors.append(f"{path}: 原生 {orig_rt} 节点不可改型，禁止设置 set.roomType")

    effective_rt = target_rt or orig_rt
    if s.get("unknownOutcome") is not None and s["unknownOutcome"] not in UNKNOWN_OUTCOMES:
        errors.append(f"{path}.set.unknownOutcome: 非法值 '{s['unknownOutcome']}'")

    if s.get("clearPotion") is True and s.get("potion"):
        errors.append(f"{path}.set: clearPotion=true 与 potion 不能同时设置")

    if w.get("act") == 3 and orig_rt == "boss":
        if "cards" in s or s.get("potion") or s.get("clearPotion") is True:
            errors.append(f"{path}: 第三幕首领没有稀有卡牌奖励和药水奖励覆写项")

    def check_id(cat: str, value: str, field_path: str):
        return check_catalog_id(cat, value, field_path, idx, errors, warnings)

    if "eventRandomization" in s:
        er = s["eventRandomization"]
        if not isinstance(er, dict) or not er:
            errors.append(f"{path}.set.eventRandomization: 必须是非空对象")
        else:
            extra_er = set(er.keys()) - EVENT_RANDOM_FIELDS
            if extra_er:
                errors.append(f"{path}.set.eventRandomization: 存在未定义字段 {sorted(extra_er)}")
            for field, category, max_len in (
                ("relics", "relics", 20),
                ("cards", "cards", 20),
                ("potions", "potions", 20),
                ("curses", "cards", 10),
            ):
                values = er.get(field)
                if values is None:
                    continue
                if not isinstance(values, list) or not values or len(values) > max_len:
                    errors.append(f"{path}.set.eventRandomization.{field}: 必须是长度 1~{max_len} 的数组")
                    continue
                for i, value in enumerate(values):
                    if not isinstance(value, str) or not value.strip():
                        errors.append(f"{path}.set.eventRandomization.{field}[{i}]: 必须是非空字符串")
                    elif field == "curses" and value.upper() not in VALID_RANDOM_CURSES:
                        errors.append(f"{path}.set.eventRandomization.curses[{i}]: '{value}' 不在合法随机诅咒池（10 张）中")
                    else:
                        check_id(category, value, f"{path}.set.eventRandomization.{field}[{i}]")

            dolls = er.get("dolls")
            if dolls is not None:
                if not isinstance(dolls, list) or not (1 <= len(dolls) <= 3):
                    errors.append(f"{path}.set.eventRandomization.dolls: 必须是长度 1~3 的数组")
                else:
                    seen_dolls = set()
                    for i, doll in enumerate(dolls):
                        if not isinstance(doll, str) or doll.upper() not in VALID_DOLLS:
                            errors.append(f"{path}.set.eventRandomization.dolls[{i}]: 非法玩偶 ID '{doll}'（仅限 {sorted(VALID_DOLLS)}）")
                        else:
                            upper = doll.upper()
                            if upper in seen_dolls:
                                errors.append(f"{path}.set.eventRandomization.dolls[{i}]: 存在重复玩偶 '{doll}'")
                            seen_dolls.add(upper)

            effective_tinker_types: list[str] = []
            card_types = er.get("tinkerTimeCardTypes")
            if card_types is not None:
                if not isinstance(card_types, list) or not (1 <= len(card_types) <= 2):
                    errors.append(f"{path}.set.eventRandomization.tinkerTimeCardTypes: 必须是长度 1~2 的数组")
                else:
                    seen_types = set()
                    for i, ctype in enumerate(card_types):
                        if not isinstance(ctype, str) or ctype.upper() not in TINKER_TYPES:
                            errors.append(f"{path}.set.eventRandomization.tinkerTimeCardTypes[{i}]: 非法牌型 '{ctype}'")
                        else:
                            upper = ctype.upper()
                            if upper in seen_types:
                                errors.append(f"{path}.set.eventRandomization.tinkerTimeCardTypes[{i}]: 存在重复牌型 '{ctype}'")
                            seen_types.add(upper)
                            effective_tinker_types.append(upper)

            if er.get("tinkerTimeType") is not None:
                ttype = er["tinkerTimeType"]
                if not isinstance(ttype, str) or ttype.upper() not in TINKER_TYPES:
                    errors.append(f"{path}.set.eventRandomization.tinkerTimeType: 非法值 '{ttype}'")
                elif not effective_tinker_types:
                    effective_tinker_types.append(ttype.upper())

            riders = er.get("tinkerTimeRiders")
            if riders is not None:
                if not isinstance(riders, list) or not (1 <= len(riders) <= 6):
                    errors.append(f"{path}.set.eventRandomization.tinkerTimeRiders: 必须是长度 1~6 的数组")
                else:
                    seen_riders = set()
                    allowed_riders = (
                        set().union(*(TINKER_RIDERS_BY_TYPE[t] for t in effective_tinker_types))
                        if effective_tinker_types
                        else TINKER_RIDERS
                    )
                    for i, rider in enumerate(riders):
                        if not isinstance(rider, str) or rider.upper() not in TINKER_RIDERS:
                            errors.append(f"{path}.set.eventRandomization.tinkerTimeRiders[{i}]: 非法值 '{rider}'")
                        else:
                            upper = rider.upper()
                            if upper in seen_riders:
                                errors.append(f"{path}.set.eventRandomization.tinkerTimeRiders[{i}]: 存在重复 rider '{rider}'")
                            seen_riders.add(upper)
                            if effective_tinker_types and upper not in allowed_riders:
                                errors.append(
                                    f"{path}.set.eventRandomization.tinkerTimeRiders[{i}]: '{rider}' 不属于已配置的牌型 {effective_tinker_types}"
                                )

            if er.get("trialCase") is not None and (not isinstance(er["trialCase"], str) or er["trialCase"].upper() not in TRIAL_CASES):
                errors.append(f"{path}.set.eventRandomization.trialCase: 非法值 '{er['trialCase']}'")
            if er.get("museumExhibit") is not None and (
                not isinstance(er["museumExhibit"], str) or er["museumExhibit"].upper() not in VALID_MUSEUM_EXHIBITS
            ):
                errors.append(
                    f"{path}.set.eventRandomization.museumExhibit: 非法展品 '{er['museumExhibit']}'（仅限 {sorted(VALID_MUSEUM_EXHIBITS)}）"
                )

            pcolors = er.get("philosopherColors")
            if pcolors is not None:
                if not isinstance(pcolors, list) or not (1 <= len(pcolors) <= 3):
                    errors.append(f"{path}.set.eventRandomization.philosopherColors: 必须是长度 1~3 的数组")
                else:
                    seen_colors = set()
                    for i, color in enumerate(pcolors):
                        if not isinstance(color, str) or color.upper() not in VALID_PHILOSOPHER_COLORS:
                            errors.append(
                                f"{path}.set.eventRandomization.philosopherColors[{i}]: 非法颜色 '{color}'（仅限 {sorted(VALID_PHILOSOPHER_COLORS)}）"
                            )
                        else:
                            upper = color.upper()
                            if upper in seen_colors:
                                errors.append(f"{path}.set.eventRandomization.philosopherColors[{i}]: 存在重复颜色 '{color}'")
                            seen_colors.add(upper)

            pcards = er.get("philosopherCards")
            if pcards is not None:
                if not isinstance(pcards, dict) or not pcards:
                    errors.append(f"{path}.set.eventRandomization.philosopherCards: 必须是非空对象")
                else:
                    for color_key, tiers in pcards.items():
                        c_upper = color_key.upper() if isinstance(color_key, str) else ""
                        if c_upper not in VALID_PHILOSOPHER_COLORS:
                            errors.append(
                                f"{path}.set.eventRandomization.philosopherCards.{color_key}: 非法颜色键（仅限 {sorted(VALID_PHILOSOPHER_COLORS)}）"
                            )
                            continue
                        if not isinstance(tiers, dict) or not tiers:
                            errors.append(f"{path}.set.eventRandomization.philosopherCards.{color_key}: 必须是非空对象")
                            continue
                        extra_tiers = set(tiers.keys()) - set(PHILOSOPHER_TIERS)
                        if extra_tiers:
                            errors.append(
                                f"{path}.set.eventRandomization.philosopherCards.{color_key}: 存在未定义字段 {sorted(extra_tiers)}"
                            )
                        for tier in PHILOSOPHER_TIERS:
                            if tier not in tiers or tiers[tier] is None:
                                continue
                            slots = tiers[tier]
                            if not isinstance(slots, list) or not slots or not any(isinstance(c, str) and c.strip() for c in slots):
                                errors.append(
                                    f"{path}.set.eventRandomization.philosopherCards.{color_key}.{tier}: 必须为至少包含 1 张非空卡牌 ID 的数组"
                                )
                                continue
                            for i, cid in enumerate(slots):
                                if cid is not None:
                                    check_id("cards", cid, f"{path}.set.eventRandomization.philosopherCards.{color_key}.{tier}[{i}]")

    if "relicRandomization" in s:
        validate_relic_randomization_map(s["relicRandomization"], f"{path}.set.relicRandomization", idx, errors, warnings)

    if s.get("encounter"):
        enc = check_id("encounters", s["encounter"], f"{path}.set.encounter")
        if enc:
            expected_tier = (
                "monster"
                if effective_rt == "unknown" and s.get("unknownOutcome") == "monster"
                else (effective_rt if effective_rt in {"monster", "elite", "boss"} else None)
            )
            if expected_tier and enc.get("rarity") != expected_tier:
                errors.append(
                    f"{path}.set.encounter: '{s['encounter']}' 属于 {enc.get('rarity')} 池，不能用于 {expected_tier} 节点（跨池请先改 set.roomType）"
                )

    for bfield in ("boss", "secondBoss"):
        if s.get(bfield):
            enc = check_id("encounters", s[bfield], f"{path}.set.{bfield}")
            if enc and enc.get("rarity") != "boss":
                errors.append(f"{path}.set.{bfield}: '{s[bfield]}' 不是首领池遭遇")

    if "cards" in s:
        cards = s["cards"]
        if not isinstance(cards, list) or not cards or not any(isinstance(c, str) and c.strip() for c in cards):
            errors.append(f"{path}.set.cards: 必须为至少包含 1 张非空卡牌 ID 的数组")
        else:
            for i, cid in enumerate(cards):
                if cid is not None:
                    check_id("cards", cid, f"{path}.set.cards[{i}]")

    if s.get("potion"):
        check_id("potions", s["potion"], f"{path}.set.potion")

    if s.get("relic"):
        check_id("relics", s["relic"], f"{path}.set.relic")

    if s.get("event"):
        ev = check_id("events", s["event"], f"{path}.set.event")
        if ev and w.get("act") is not None and isinstance(ev.get("acts"), list) and ev["acts"]:
            if w["act"] not in ev["acts"]:
                warnings.append(
                    f"{path}.set.event: '{s['event']}' 常规合法幕次为 {ev['acts']}，当前步骤 act={w['act']}"
                )

    if s.get("ancient"):
        anc = check_id("ancients", s["ancient"], f"{path}.set.ancient")
        if anc and w.get("act") is not None and isinstance(anc.get("acts"), list):
            if w["act"] not in anc["acts"]:
                warnings.append(
                    f"{path}.set.ancient: '{s['ancient']}' 常规出现幕次为 {anc['acts']}，当前步骤 act={w['act']}"
                )

    if "ancientSlots" in s:
        slots = s["ancientSlots"]
        if not isinstance(slots, list) or not (1 <= len(slots) <= 3):
            errors.append(f"{path}.set.ancientSlots: 长度必须在 1~3 之间")
        else:
            for i, rid in enumerate(slots):
                if rid is not None:
                    check_id("relics", rid, f"{path}.set.ancientSlots[{i}]")

    if "shop" in s:
        shop = s["shop"]
        if not isinstance(shop, dict):
            errors.append(f"{path}.set.shop: 必须是对象")
        else:
            limits = {"cards": 7, "relics": 3, "potions": 3}
            extra_shop = set(shop.keys()) - set(limits.keys())
            if extra_shop:
                errors.append(f"{path}.set.shop: 存在未定义字段 {sorted(extra_shop)}")
            for bucket, max_len in limits.items():
                arr = shop.get(bucket)
                if arr is None:
                    continue
                if not isinstance(arr, list) or len(arr) > max_len:
                    errors.append(f"{path}.set.shop.{bucket}: 必须为长度 <= {max_len} 的数组")
                    continue
                for i, entry in enumerate(arr):
                    if entry is None:
                        continue
                    if not isinstance(entry, dict) or not entry.get("id"):
                        errors.append(f"{path}.set.shop.{bucket}[{i}]: 必须包含非空 id 或为 null")
                        continue
                    if entry.get("price") is not None and (not isinstance(entry["price"], int) or entry["price"] < 0):
                        errors.append(f"{path}.set.shop.{bucket}[{i}].price: 必须为 >= 0 的整数或 null")
                    check_id(bucket, entry["id"], f"{path}.set.shop.{bucket}[{i}].id")

    for b_idx, br in enumerate(step.get("branches") or []):
        for t_idx, sub in enumerate(br.get("then") or []):
            validate_step(sub, f"{path}.branches[{b_idx}].then[{t_idx}]", idx, errors, warnings)


def cmd_validate(args: argparse.Namespace) -> int:
    target = Path(args.file)
    try:
        doc = json.loads(target.read_text(encoding="utf-8"))
    except Exception as exc:
        print(f"ERROR: 无法解析 JSON：{exc}")
        return 2

    errors: list[str] = []
    warnings: list[str] = []
    idx = index_catalog()

    for req in ("schemaVersion", "id", "policy", "steps"):
        if req not in doc:
            errors.append(f"顶层缺少必选字段 '{req}'")
    extra_top = set(doc.keys()) - TOP_FIELDS
    if extra_top:
        errors.append(f"顶层存在未定义字段 {sorted(extra_top)}")
    if doc.get("schemaVersion") != 1:
        errors.append("schemaVersion 必须为 1")
    if "seed" in doc and doc["seed"] is not None:
        if not isinstance(doc["seed"], str) or not doc["seed"].strip():
            errors.append("seed 必须是非空字符串")
    if "ascension" in doc and doc["ascension"] is not None:
        if isinstance(doc["ascension"], bool) or not isinstance(doc["ascension"], int) or not (0 <= doc["ascension"] <= 10):
            errors.append("ascension 必须是 0~10 的整数")
    policy = doc.get("policy") or {}
    if policy.get("unmatched") not in {"vanilla", "error"}:
        errors.append("policy.unmatched 必须为 'vanilla' 或 'error'")
    if policy.get("conflict") not in {"error", "first"}:
        errors.append("policy.conflict 必须为 'error' 或 'first'")
    if not isinstance(policy.get("strictIds"), bool):
        errors.append("policy.strictIds 必须为布尔值")

    if "relicRandomization" in doc:
        validate_relic_randomization_map(doc["relicRandomization"], "relicRandomization", idx, errors, warnings)

    if "transformQueues" in doc:
        validate_transform_queues(doc["transformQueues"], "transformQueues", idx, errors, warnings)

    seen_ids = set()
    for i, step in enumerate(doc.get("steps") or []):
        sid = step.get("id") if isinstance(step, dict) else None
        if sid in seen_ids:
            errors.append(f"steps[{i}].id: 重复步骤 ID '{sid}'")
        elif sid:
            seen_ids.add(sid)
        validate_step(step, f"steps[{i}]", idx, errors, warnings)

    for w in warnings:
        print(f"WARN: {w}")
    for e in errors:
        print(f"ERROR: {e}")

    if errors:
        print(f"校验失败：{len(errors)} 个错误，{len(warnings)} 个警告。")
        return 1
    print(f"校验通过：{len(doc.get('steps') or [])} 个步骤，0 个错误，{len(warnings)} 个警告。")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="STS2 剧本查词与校验工具")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_search = sub.add_parser("search", help="按中文名或 ID 检索合法模型 ID")
    p_search.add_argument("category", choices=["all", "cards", "relics", "potions", "events", "ancients", "encounters"])
    p_search.add_argument("query", nargs="?", default="", help="中文名或 ID 关键词（留空列出全部）")
    p_search.add_argument("--pool", help="按来源/章节主题过滤，如 ironclad / overgrowth / shared")
    p_search.add_argument("--rarity", help="按稀有度或遭遇级别过滤，如 rare / shop / monster / elite / boss")
    p_search.add_argument("--act", type=int, help="按合法幕次过滤（1/2/3）")
    p_search.add_argument("--include-multiplayer", action="store_true", help="搜索卡牌时包含联机专属卡")
    p_search.add_argument("--limit", type=int, default=30, help="最多显示条数")
    p_search.set_defaults(func=cmd_search)

    p_val = sub.add_parser("validate", help="校验剧本 JSON 是否符合 Schema 与全部业务规则")
    p_val.add_argument("file", help="待校验的剧本 JSON 文件路径")
    p_val.set_defaults(func=cmd_validate)

    args = parser.parse_args()
    return args.func(args)


if __name__ == "__main__":
    sys.exit(main())
