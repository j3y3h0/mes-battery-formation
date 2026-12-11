#!/usr/bin/env python3
"""여러 테스트 프로젝트의 coverlet cobertura 결과를 어셈블리별로 합쳐(라인 합집합) 표로 출력하고 기준을 검사한다.

사용: python3 scripts/coverage.py <결과 폴더> [--min Mes.Domain=80 --min Mes.Application=80] [--md 출력.md]
같은 어셈블리를 여러 테스트 프로젝트가 덮으므로, 파일·라인 단위로 '한 번이라도 실행됨'을 합친다.
"""
import argparse
import pathlib
import sys
import xml.etree.ElementTree as ET


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("root")
    ap.add_argument("--min", action="append", default=[], help="어셈블리=최소 라인 커버리지(%%)")
    ap.add_argument("--md", help="마크다운 표를 쓸 파일(예: $GITHUB_STEP_SUMMARY)")
    a = ap.parse_args()

    lines: dict[str, dict[tuple[str, int], bool]] = {}
    branches: dict[str, dict[tuple[str, int], tuple[int, int]]] = {}
    files = list(pathlib.Path(a.root).rglob("coverage.cobertura.xml"))
    if not files:
        print(f"cobertura 결과가 없습니다: {a.root}", file=sys.stderr)
        return 2
    for f in files:
        for pkg in ET.parse(f).getroot().iter("package"):
            name = pkg.get("name", "?")
            if name.endswith(".Tests"):
                continue
            pl = lines.setdefault(name, {})
            pb = branches.setdefault(name, {})
            for cls in pkg.iter("class"):
                fn = cls.get("filename", "")
                for ln in cls.iter("line"):
                    key = (fn, int(ln.get("number", "0")))
                    pl[key] = pl.get(key, False) or int(ln.get("hits", "0")) > 0
                    cc = ln.get("condition-coverage")  # "50% (1/2)"
                    if cc and "(" in cc:
                        hit, tot = (int(x) for x in cc.split("(")[1].rstrip(")").split("/"))
                        old = pb.get(key, (0, tot))
                        pb[key] = (max(old[0], hit), tot)

    rows = []
    for name in sorted(lines):
        pl = lines[name]
        covered, total = sum(pl.values()), len(pl)
        bh = sum(h for h, _ in branches[name].values())
        bt = sum(t for _, t in branches[name].values())
        rows.append((name, covered, total, 100.0 * covered / total if total else 0.0, 100.0 * bh / bt if bt else None))

    out = ["| 어셈블리 | 라인 | 라인 % | 분기 % |", "|---|---:|---:|---:|"]
    for n, c, t, p, b in rows:
        out.append(f"| {n} | {c}/{t} | {p:.1f} | {'—' if b is None else f'{b:.1f}'} |")
    table = "\n".join(out)
    print(table)
    if a.md:
        with open(a.md, "a", encoding="utf-8") as fh:
            fh.write("### 커버리지(라인 합집합, coverlet)\n\n" + table + "\n")

    failed = False
    for spec in a.min:
        name, _, pct = spec.partition("=")
        row = next((r for r in rows if r[0] == name), None)
        if row is None:
            print(f"기준 실패: {name} 결과 없음", file=sys.stderr)
            failed = True
        elif row[3] < float(pct):
            print(f"기준 실패: {name} {row[3]:.1f}% < {pct}%", file=sys.stderr)
            failed = True
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
