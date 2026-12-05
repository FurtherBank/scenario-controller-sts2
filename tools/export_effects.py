#!/usr/bin/env python3
"""Render full STS2 cards, relics, potions, and events effects from local .pck + ScenarioModelDumper JSON."""

from __future__ import annotations

import argparse
import json
import re
import struct
from collections import defaultdict
from pathlib import Path

DEFAULT_PACK = (
    Path.home()
    / "Library/Application Support/Steam/steamapps/common/Slay the Spire 2/SlayTheSpire2.app/Contents/Resources/Slay the Spire 2.pck"
)
REPO_ROOT = Path(__file__).resolve().parents[1]
CATALOG_PATH = REPO_ROOT / "skills/sts2-scenario-author/references/catalog.json"
OUT_DIR = REPO_ROOT / "skills/sts2-scenario-author/references/effects"

KW_ZH = {
    "Exhaust": "消耗",
    "Innate": "固有",
    "Ethereal": "虚无",
    "Retain": "保留",
    "Unplayable": "不能被打出",
    "Sly": "狡猾",
    "Eternal": "永恒",
}
TYPE_ZH = {"Attack": "攻击", "Skill": "技能", "Power": "能力", "Status": "状态", "Curse": "诅咒", "Quest": "任务"}
RARITY_ZH = {
    "Basic": "基础",
    "Common": "普通",
    "Uncommon": "罕见",
    "Rare": "稀有",
    "Ancient": "先古",
    "Event": "事件",
    "Token": "衍生",
    "Curse": "诅咒",
    "Status": "状态",
    "Quest": "任务",
    "Starter": "初始",
    "Shop": "商店",
    "Boss": "首领",
    "Special": "特殊",
}
POOL_ZH = {
    "ironclad": "铁甲战士",
    "silent": "静默猎手",
    "defect": "故障机器人",
    "necrobinder": "亡灵契师",
    "regent": "储君",
    "colorless": "无色",
    "shared": "通用",
    "event": "事件",
    "ancient": "先古",
    "curse": "诅咒",
    "status": "状态",
    "token": "衍生",
    "quest": "任务",
    "deprecated": "弃用",
    "other": "其他",
}
USAGE_ZH = {"CombatOnly": "仅战斗内", "AnyTime": "随时可用", "Automatic": "自动触发"}


def read_pck_json(pack: Path, target_paths: set[str]) -> dict[str, dict]:
    out: dict[str, dict] = {}
    with pack.open("rb") as h:
        if h.read(4) != b"GDPC":
            raise RuntimeError(f"Not a Godot PCK: {pack}")
        struct.unpack("<5I", h.read(20))
        file_base, directory = struct.unpack("<QQ", h.read(16))
        h.seek(directory)
        count = struct.unpack("<I", h.read(4))[0]
        locs: dict[str, tuple[int, int]] = {}
        for _ in range(count):
            length = struct.unpack("<I", h.read(4))[0]
            path = h.read(length).split(b"\x00", 1)[0].decode("utf-8")
            offset, size = struct.unpack("<QQ", h.read(16))
            h.read(20)
            if path in target_paths:
                locs[path] = (file_base + offset, size)
        for p, (off, sz) in locs.items():
            h.seek(off)
            out[p] = json.loads(h.read(sz))
    return out


def fmt_num(v) -> str:
    if isinstance(v, float) and v.is_integer():
        return str(int(v))
    return str(v)


def split_top_level(s: str, sep: str = "|") -> list[str]:
    parts, buf, depth = [], [], 0
    for ch in s:
        if ch == "{":
            depth += 1
            buf.append(ch)
        elif ch == "}":
            depth -= 1
            buf.append(ch)
        elif ch == sep and depth == 0:
            parts.append("".join(buf))
            buf = []
        else:
            buf.append(ch)
    parts.append("".join(buf))
    return parts


def render_template(text: str, vars_map: dict, is_upgraded: bool = False, current_val=None) -> str:
    out: list[str] = []
    i, n = 0, len(text)
    while i < n:
        if text[i] == "{":
            depth, j = 1, i + 1
            while j < n and depth > 0:
                if text[j] == "{":
                    depth += 1
                elif text[j] == "}":
                    depth -= 1
                j += 1
            out.append(eval_token(text[i + 1 : j - 1], vars_map, is_upgraded, current_val))
            i = j
        else:
            out.append(text[i])
            i += 1
    rendered = "".join(out)
    rendered = re.sub(r"\[/?[a-zA-Z0-9_= #.,-]+\]", "", rendered)
    rendered = re.sub(r"\s*\n\s*", "；", rendered).strip()
    rendered = rendered.replace("能量耗能", "耗能").replace("辉星辉星", "辉星")
    return rendered


def eval_token(token: str, vars_map: dict, is_upgraded: bool, current_val=None) -> str:
    if token.startswith("InCombat:"):
        branches = split_top_level(token[len("InCombat:") :])
        return render_template(branches[1] if len(branches) > 1 else "", vars_map, is_upgraded, current_val)

    if token.startswith("IsMultiplayer:"):
        branches = split_top_level(token[len("IsMultiplayer:") :])
        return render_template(branches[1] if len(branches) > 1 else "", vars_map, is_upgraded, current_val)

    if token.startswith("HasRider:"):
        return "；附加打造时间所选 Rider 效果"

    if token == ":diff()" and current_val is not None:
        return fmt_num(current_val)

    if token.startswith("IfUpgraded:show:"):
        branches = split_top_level(token[len("IfUpgraded:show:") :])
        chosen = branches[0] if is_upgraded else (branches[1] if len(branches) > 1 else "")
        return render_template(chosen, vars_map, is_upgraded, current_val)

    if token.startswith("IsTargeting:"):
        branches = split_top_level(token[len("IsTargeting:") :])
        return render_template(branches[1] if len(branches) > 1 else branches[0], vars_map, is_upgraded, current_val)

    if token == "singleStarIcon":
        return "辉星"

    m = re.match(r"^energyPrefix:energyIcons\((\d+)\)$", token)
    if m:
        return "能量"

    m = re.match(r"^([A-Za-z0-9_]+):energyIcons\(\)$", token)
    if m:
        v = vars_map.get(m.group(1))
        return f"{fmt_num(v)}点能量" if v is not None else "能量"

    m = re.match(r"^([A-Za-z0-9_]+):starIcons\(\)$", token)
    if m:
        v = vars_map.get(m.group(1))
        return f"{fmt_num(v)}点辉星" if v is not None else "辉星"

    m = re.match(r"^([A-Za-z0-9_]+):choose\(([^)]+)\):(.*)$", token, re.S)
    if m:
        var_name, target_val, body = m.groups()
        raw_val = vars_map.get(var_name, "")
        actual = fmt_num(raw_val)
        branches = split_top_level(body)
        chosen = branches[0] if actual == target_val.strip() else (branches[1] if len(branches) > 1 else "")
        return render_template(chosen, vars_map, is_upgraded, current_val=raw_val)

    m = re.match(r"^([A-Za-z0-9_]+):plural:(.*)$", token, re.S)
    if m:
        var_name, body = m.groups()
        v = vars_map.get(var_name, 0)
        branches = split_top_level(body)
        idx = 0 if str(fmt_num(v)) == "1" else (1 if len(branches) > 1 else 0)
        return render_template(branches[idx], vars_map, is_upgraded, current_val=v)

    m = re.match(r"^([A-Za-z0-9_]+)(?:\.StringValue)?:cond:(.*)$", token, re.S)
    if m:
        var_name, body = m.groups()
        v = vars_map.get(var_name)
        branches = split_top_level(body)
        truthy = bool(v) and str(v) not in ("0", "0.0", "")
        chosen = branches[0] if truthy else (branches[1] if len(branches) > 1 else "")
        return render_template(chosen, vars_map, is_upgraded, current_val=v)

    m = re.match(r"^([A-Za-z0-9_]+):(diff|inverseDiff|percentMore|percentLess|abs)\(\)$", token)
    if m:
        var_name, fmt = m.groups()
        v = vars_map.get(var_name)
        if v is None:
            return f"<{var_name}>"
        if fmt == "percentMore":
            pct = (float(v) - 1.0) * 100.0 if float(v) < 10 else float(v)
            return fmt_num(round(pct))
        if fmt == "percentLess":
            pct = (1.0 - float(v)) * 100.0 if float(v) <= 1.0 else float(v)
            return fmt_num(round(pct))
        if fmt == "abs":
            return fmt_num(abs(float(v)))
        return fmt_num(v)

    # Plain variable reference {VarName}
    if re.match(r"^[A-Za-z0-9_]+$", token):
        if token in vars_map:
            val = vars_map[token]
            return fmt_num(val) if val != "" else f"<{token}>"
        return f"<{token}>"

    return f"<?{token}>"


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--dump", default="/tmp/sts2-models-dump.json")
    parser.add_argument("--pack", default=str(DEFAULT_PACK))
    parser.add_argument("--out", default=str(OUT_DIR))
    args = parser.parse_args()

    dump = json.loads(Path(args.dump).read_text(encoding="utf-8"))
    catalog = json.loads(CATALOG_PATH.read_text(encoding="utf-8"))
    pck = read_pck_json(
        Path(args.pack),
        {
            "localization/zhs/cards.json",
            "localization/zhs/relics.json",
            "localization/zhs/potions.json",
            "localization/zhs/events.json",
        },
    )
    loc_cards = pck["localization/zhs/cards.json"]
    loc_relics = pck["localization/zhs/relics.json"]
    loc_potions = pck["localization/zhs/potions.json"]
    loc_events = pck["localization/zhs/events.json"]

    cat_events = {e["id"].upper(): e for e in catalog.get("events", [])}
    cat_relics = {r["id"].upper(): r for r in catalog.get("relics", [])}
    cat_cards = {c["id"].upper(): c for c in catalog.get("cards", [])}
    cat_potions = {p["id"].upper(): p for p in catalog.get("potions", [])}

    unresolved = []

    # 1. Cards
    cards_out = []
    for item in dump["cards"]:
        cid = item["id"]
        title = loc_cards.get(f"{cid}.title", cid)
        tmpl = loc_cards.get(f"{cid}.description", "")
        base_desc = render_template(tmpl, item["vars"], False)
        upg_desc = render_template(tmpl, item["upgradedVars"], True) if item["canUpgrade"] else base_desc
        for label, txt in (("base", base_desc), ("upg", upg_desc)):
            if any(tok in txt for tok in ("{", "}", "<?", "%%")):
                unresolved.append(("card", cid, label, txt))
        cards_out.append(
            {
                "id": cid,
                "name": title,
                "pool": item["pool"],
                "inCatalog": cid in cat_cards,
                "rarity": item["rarity"],
                "type": item["type"],
                "multiplayer": item["multiplayer"],
                "cost": item["cost"],
                "upgradedCost": item["upgradedCost"],
                "starCost": item["starCost"],
                "upgradedStarCost": item["upgradedStarCost"],
                "keywords": item["keywords"],
                "upgradedKeywords": item["upgradedKeywords"],
                "description": base_desc,
                "upgradedDescription": upg_desc if upg_desc != base_desc else None,
            }
        )

    # 2. Relics
    relics_out = []
    for item in dump["relics"]:
        rid = item["id"]
        title = loc_relics.get(f"{rid}.title", rid)
        tmpl = loc_relics.get(f"{rid}.description", "")
        desc = render_template(tmpl, item["vars"], False)
        if any(tok in desc for tok in ("{", "}", "<?", "%%")):
            unresolved.append(("relic", rid, "desc", desc))
        relics_out.append(
            {
                "id": rid,
                "name": title,
                "pool": item["pool"],
                "inCatalog": rid in cat_relics,
                "rarity": item["rarity"],
                "cost": cat_relics.get(rid, {}).get("cost"),
                "description": desc,
            }
        )

    # 3. Potions
    potions_out = []
    for item in dump["potions"]:
        pid = item["id"]
        title = loc_potions.get(f"{pid}.title", pid)
        tmpl = loc_potions.get(f"{pid}.description", "")
        desc = render_template(tmpl, item["vars"], False)
        if any(tok in desc for tok in ("{", "}", "<?", "%%")):
            unresolved.append(("potion", pid, "desc", desc))
        potions_out.append(
            {
                "id": pid,
                "name": title,
                "pool": item["pool"],
                "inCatalog": pid in cat_potions,
                "rarity": item["rarity"],
                "usage": item["usage"],
                "description": desc,
            }
        )

    # 4. Events (extract title + all page options)
    events_out = []
    for item in dump["events"]:
        eid = item["id"]
        title = loc_events.get(f"{eid}.title", eid)
        prefix = f"{eid}.pages."
        options_map: dict[str, dict[str, str]] = {}
        for k, v in loc_events.items():
            if not k.startswith(prefix):
                continue
            m = re.match(rf"^{re.escape(eid)}\.pages\.([^.]+)\.options\.([^.]+)\.(title|description)$", k)
            if not m:
                continue
            page, opt, kind = m.groups()
            key = f"{page}.{opt}"
            options_map.setdefault(key, {"page": page, "option": opt, "title": "", "description": ""})
            rendered = render_template(v, item["vars"], False)
            if any(tok in rendered for tok in ("{", "}", "<?", "%%")):
                unresolved.append(("event", eid, key, rendered))
            options_map[key][kind] = rendered

        opts = [
            o
            for _, o in sorted(options_map.items())
            if o["title"] or o["description"]
        ]
        ev_meta = cat_events.get(eid, {})
        events_out.append(
            {
                "id": eid,
                "name": title,
                "isShared": item["isShared"],
                "isAncient": item["isAncient"],
                "acts": ev_meta.get("acts"),
                "pools": ev_meta.get("pools"),
                "options": opts,
            }
        )

    out_dir = Path(args.out)
    out_dir.mkdir(parents=True, exist_ok=True)

    # Write structured effects.json
    (out_dir / "effects.json").write_text(
        json.dumps(
            {
                "gameVersion": "0.114.0",
                "counts": {
                    "cards": len(cards_out),
                    "relics": len(relics_out),
                    "potions": len(potions_out),
                    "events": len(events_out),
                },
                "cards": cards_out,
                "relics": relics_out,
                "potions": potions_out,
                "events": events_out,
            },
            ensure_ascii=False,
            indent=2,
        ),
        encoding="utf-8",
    )

    # Write Agent-friendly Markdown files
    # cards.md
    card_groups: dict[str, list[dict]] = defaultdict(list)
    for c in cards_out:
        card_groups[c["pool"]].append(c)
    pool_order = ["ironclad", "silent", "defect", "necrobinder", "regent", "colorless", "event", "ancient", "quest", "status", "curse", "token", "other"]
    md_cards = [
        "# 全量卡牌效果参考（游戏版本 0.114.0）",
        "",
        f"共收录 {len(cards_out)} 张卡牌（含全部角色池、无色、事件、先古、状态与诅咒牌）。每行格式：`中文名 (ID) | 稀有度类型 | 费用(基础→升级) | 关键词 | 效果 | 升级变化`。",
        "",
    ]
    for pool in pool_order + [p for p in sorted(card_groups) if p not in pool_order]:
        items = card_groups.get(pool)
        if not items:
            continue
        md_cards.append(f"## {POOL_ZH.get(pool, pool)}（{pool}，{len(items)} 张）")
        md_cards.append("")
        for c in items:
            cost = c["cost"] if c["cost"] == c["upgradedCost"] else f"{c['cost']}→{c['upgradedCost']}"
            star = ""
            if c["starCost"] is not None:
                star = f"/{c['starCost']}星" if c["starCost"] == c["upgradedStarCost"] else f"/{c['starCost']}→{c['upgradedStarCost']}星"
            kw_b = [KW_ZH.get(k, k) for k in c["keywords"]]
            kw_u = [KW_ZH.get(k, k) for k in c["upgradedKeywords"]]
            kw_str = "、".join(kw_b)
            if kw_b != kw_u:
                kw_str = f"{kw_str or '无'}→{'、'.join(kw_u) or '无'}"
            mp = " [联机]" if c["multiplayer"] else ""
            kw_part = f" | 关键词:{kw_str}" if kw_str else ""
            upg_part = f" | 升级：{c['upgradedDescription']}" if c["upgradedDescription"] else ""
            md_cards.append(
                f"- **{c['name']}** (`{c['id']}`){mp} | {RARITY_ZH.get(c['rarity'], c['rarity'])}{TYPE_ZH.get(c['type'], c['type'])} | {cost}费{star}{kw_part} | {c['description']}{upg_part}"
            )
        md_cards.append("")
    (out_dir / "cards.md").write_text("\n".join(md_cards), encoding="utf-8")

    # relics.md
    relic_groups: dict[str, list[dict]] = defaultdict(list)
    for r in relics_out:
        relic_groups[r["pool"]].append(r)
    md_relics = [
        "# 全量遗物效果参考（游戏版本 0.114.0）",
        "",
        f"共收录 {len(relics_out)} 个遗物。每行格式：`中文名 (ID) | 稀有度 | 商店参考价 | 效果`。",
        "",
    ]
    for pool in ["shared", "ironclad", "silent", "defect", "necrobinder", "regent", "event", "ancient", "other"] + [
        p for p in sorted(relic_groups) if p not in {"shared", "ironclad", "silent", "defect", "necrobinder", "regent", "event", "ancient", "other"}
    ]:
        items = relic_groups.get(pool)
        if not items:
            continue
        md_relics.append(f"## {POOL_ZH.get(pool, pool)}（{pool}，{len(items)} 个）")
        md_relics.append("")
        for r in items:
            price = f" | 约{r['cost']}金" if r["cost"] else ""
            md_relics.append(
                f"- **{r['name']}** (`{r['id']}`) | {RARITY_ZH.get(r['rarity'], r['rarity'])}{price} | {r['description']}"
            )
        md_relics.append("")
    (out_dir / "relics.md").write_text("\n".join(md_relics), encoding="utf-8")

    # potions.md
    potion_groups: dict[str, list[dict]] = defaultdict(list)
    for p in potions_out:
        potion_groups[p["pool"]].append(p)
    md_potions = [
        "# 全量药水效果参考（游戏版本 0.114.0）",
        "",
        f"共收录 {len(potions_out)} 瓶药水。每行格式：`中文名 (ID) | 稀有度 | 使用时机 | 效果`。",
        "",
    ]
    for pool in ["shared", "ironclad", "silent", "defect", "necrobinder", "regent", "event", "other"] + [
        p for p in sorted(potion_groups) if p not in {"shared", "ironclad", "silent", "defect", "necrobinder", "regent", "event", "other"}
    ]:
        items = potion_groups.get(pool)
        if not items:
            continue
        md_potions.append(f"## {POOL_ZH.get(pool, pool)}（{pool}，{len(items)} 瓶）")
        md_potions.append("")
        for p in items:
            md_potions.append(
                f"- **{p['name']}** (`{p['id']}`) | {RARITY_ZH.get(p['rarity'], p['rarity'])} | {USAGE_ZH.get(p['usage'], p['usage'])} | {p['description']}"
            )
        md_potions.append("")
    (out_dir / "potions.md").write_text("\n".join(md_potions), encoding="utf-8")

    # events.md
    md_events = [
        "# 全量事件选项与效果参考（游戏版本 0.114.0）",
        "",
        f"共收录 {len(events_out)} 个事件。列出事件中文名、ID、合法幕次及各阶段选项效果。",
        "",
    ]
    for e in events_out:
        acts_str = f"幕次:{e['acts']}" if e["acts"] else ("通用" if e["isShared"] else "专属/特殊")
        md_events.append(f"## {e['name']}（`{e['id']}`，{acts_str}）")
        md_events.append("")
        if not e["options"]:
            md_events.append("- （无静态选项文案或为特殊交互事件）")
        else:
            for o in e["options"]:
                desc = f"：{o['description']}" if o["description"] else ""
                md_events.append(f"- **{o['title'] or o['option']}** (`{o['page']}.{o['option']}`){desc}")
        md_events.append("")
    (out_dir / "events.md").write_text("\n".join(md_events), encoding="utf-8")

    print(
        f"Exported to {out_dir}: cards={len(cards_out)}, relics={len(relics_out)}, potions={len(potions_out)}, events={len(events_out)}"
    )
    print(f"Unresolved placeholders: {len(unresolved)}")
    for u in unresolved[:30]:
        print("  UNRESOLVED:", u)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
