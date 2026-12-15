"""로컬 가상 공장. DB 서버, DB 파일, Docker 없이 실행한다."""

import argparse
import json
import os
import re
import secrets
import shutil
import signal
import socket
import subprocess
import sys
import time
from datetime import datetime
from pathlib import Path
from urllib.error import URLError
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[1]
WEB = ROOT / "src/web"
API = "http://127.0.0.1:5100"
CHAT = "http://127.0.0.1:5810"
SITE = "http://127.0.0.1:5300"


def command(name):
    path = shutil.which(name)
    if not path:
        raise SystemExit(f"{name} 설치와 PATH를 확인하세요.")
    return path


def request(url, body=None, token=None):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    data = json.dumps(body).encode() if body else None
    with urlopen(Request(url, data=data, headers=headers), timeout=30) as response:
        return response.read()


def login(user):
    return json.loads(
        request(API + "/api/v1/auth/token", {"userId": user, "readOnly": True})
    )["accessToken"]


def streamed_reply(raw):
    """웹 프록시가 전달한 토큰과 최종 응답이 일치해야 한다."""
    tokens = []
    result = None
    for block in raw.decode().replace("\r\n", "\n").strip().split("\n\n"):
        fields = dict(line.split(": ", 1) for line in block.splitlines())
        event = fields["event"]
        data = json.loads(fields["data"])
        if event == "error" or result is not None:
            raise ValueError("채팅 스트림 오류 또는 종료 후 추가 이벤트")
        if event == "token":
            tokens.append(data["text"])
        elif event == "done":
            result = data
    if not result or not tokens or "".join(tokens) != result["answer"]:
        raise ValueError("채팅 스트림 누락 또는 최종 답변 불일치")
    return result


def verify_defects(quality, reply):
    """현황판 집계 → MES 원문 → 인용 → 표시된 답변을 순서대로 대조한다."""
    if (
        not reply["guard"]["passed"]
        or reply["fallback_used"]
        or not any(
            t["name"] == "mes_defect_spike" and t["ok"] for t in reply["tool_calls"]
        )
    ):
        raise ValueError("불량 조회 도구 또는 근거 검사 실패")
    sentences = quality["sentences"]
    total = f"({quality['ng']}/{quality['cells']})"
    if not sentences or total not in sentences[0]["text"]:
        raise ValueError(f"현황판 전체 불량 집계 불일치: {total}")
    for factor in quality["candidates"]:
        if factor["dimension"] != "설비":
            continue
        expected = f"설비 {factor['value']}: NG 율 "
        ratio = f"({factor['ng']}/{factor['cells']})"
        if not any(expected in s["text"] and ratio in s["text"] for s in sentences):
            raise ValueError(f"설비별 불량 집계 불일치: {factor['value']} {ratio}")

    verify_evidence(reply, sentences, "defect_spike", "GET /api/v1/insights/defects")


def verify_equipment(row, reply):
    if (
        not reply["guard"]["passed"]
        or reply["fallback_used"]
        or not any(t["name"] == "mes_equipment_status" and t["ok"] for t in reply["tool_calls"])
    ):
        raise ValueError("설비 상태 조회 실패")
    equipment, state, alarms = row["id"], row["state"], row["activeAlarms"]
    stale = "있음" if row["communicationStale"] else "없음"
    label = "통신 지연으로 현재 상태 미확인, 마지막 기록" if row["communicationStale"] else "현황판 상태"
    sentence = {
        "text": f"설비 {equipment} {label} {state}, 활성 알람 {alarms}건, 통신 지연 {stale}.",
        "evidence": [
            {"key": "설비", "value": equipment},
            {"key": "상태", "value": state},
            {"key": "활성 알람", "value": str(alarms)},
            {"key": "통신 지연", "value": stale},
        ],
    }
    verify_evidence(reply, [sentence], "equipment_status", "GET /api/v1/dashboard")


def verify_evidence(reply, sentences, tool, source):
    evidence = reply["evidence"]
    if len(evidence) != len(sentences):
        raise ValueError("MES 원문과 채팅 근거 개수 불일치")
    lines = reply["answer"].splitlines()
    if len(lines) != len(sentences) + 1 or not lines[0].startswith("(데모 모델:"):
        raise ValueError("채팅 답변에 예상하지 않은 문장이 있습니다")
    for i, (sentence, item) in enumerate(zip(sentences, evidence, strict=True)):
        key = f"mes:{tool}#{i}"
        pairs = ", ".join(f"{p['key']}={p['value']}" for p in sentence["evidence"])
        text = f"{sentence['text']} (근거: {pairs})"
        if (
            item["source"] != source
            or item["id"] != key
            or item["text"] != text
        ):
            raise ValueError(f"MES 원문과 채팅 근거 불일치: {key}")
        # 규칙 모델은 소수점을 보존하고 문장 끝 구두점만 세미콜론으로 표시한다.
        rendered = re.sub(r"(?<!\d)[.!?。](?=\s)", ";", text)
        if f"- {rendered} [근거: {key}]" not in lines:
            raise ValueError(f"채팅 답변 또는 인용 불일치: {key}")


def evidence_time(item):
    value = item.get("as_of")
    if not isinstance(value, str):
        raise ValueError("근거 시각 누락")
    stamp = datetime.fromisoformat(value.replace("Z", "+00:00"))
    if stamp.tzinfo is None:
        raise ValueError("근거 시각 시간대 누락")
    return stamp


def verify_handover(reply, equipment, defects):
    """이미 현황판과 대조한 두 단독 조회 결과를 초안 각 항목에서 다시 확인한다."""
    if not reply["guard"]["passed"] or reply["fallback_used"]:
        raise ValueError("인수인계 근거 검사 실패")
    expected = ["교대 인수인계 초안"]
    for title, item in [
        ("지정 설비 현재 상태", equipment["evidence"][0]),
        ("전체 라인 최근 하루 품질", defects["evidence"][0]),
    ]:
        matches = [e for e in reply["evidence"] if e["id"] == item["id"]]
        if len(matches) != 1 or any(matches[0][k] != item[k] for k in ("text", "source")):
            raise ValueError(f"인수인계 근거 누락 또는 변경 {title}")
        if evidence_time(matches[0]) < evidence_time(item):
            raise ValueError(f"이전 조회보다 오래된 인수인계 근거 {title}")
        if "현재 상태 미확인" in item["text"]:
            title = "지정 설비 마지막 기록"
        text = item["text"].split(" (근거:", 1)[0].rstrip(".")
        text = re.sub(r"(?<!\d)[.!?。](?=\s)", ",", text)
        expected.append(f"- {title} · {text} [근거: {item['id']}]")
    if reply["answer"].splitlines() != expected:
        raise ValueError("인수인계 항목 또는 인용 불일치")


def check_scenarios(run):
    """각 공장을 종료한 뒤 다음 공장을 시작한다. 한 건이라도 실패하면 종료 코드가 달라진다."""
    failed = []
    names = ("normal", "spike", "fault", "stale")
    for name in names:
        print(f"[{name}] 검증 시작", flush=True)
        try:
            run(name)
        except (SystemExit, OSError, ValueError, KeyError, TypeError, IndexError, StopIteration, subprocess.SubprocessError) as exc:
            if isinstance(exc, SystemExit) and exc.code in (None, 0):
                raise
            failed.append(name)
            print(f"[{name}] 실패 · {type(exc).__name__} {exc}", file=sys.stderr, flush=True)
        else:
            print(f"[{name}] 통과", flush=True)
    if failed:
        raise SystemExit("실패 시나리오 " + ", ".join(failed))
    print(f"시나리오 {len(names)}개 모두 통과")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--copilot", type=Path, metavar="PATH", help="mes-battery-copilot 저장소 경로"
    )
    parser.add_argument(
        "--check", action="store_true", help="시작 및 조회 확인 후 종료"
    )
    scenarios = {
        "mixed": "종합",
        "normal": "정상 생산",
        "spike": "불량 급증",
        "fault": "설비 고장",
        "stale": "설비 통신 지연",
    }
    selection = parser.add_mutually_exclusive_group()
    selection.add_argument(
        "--check-all", action="store_true", help="정상·불량 급증·설비 고장·통신 지연을 순서대로 점검 후 종료"
    )
    selection.add_argument(
        "--scenario", choices=scenarios, default="mixed", help="가상 공장 초기 상태"
    )
    parser.add_argument("--seed", type=int, default=34, help="측정값 생성 시드")
    args = parser.parse_args()
    if not 0 <= args.seed <= 2147483647:
        parser.error("시드는 0~2147483647 사이의 정수여야 합니다.")
    dotnet, node = command("dotnet"), command("node")
    if args.copilot:
        command("uv")
        if not (args.copilot / "scripts/local_demo.py").is_file():
            parser.error("Copilot 저장소 경로를 확인하세요.")
    for port in [5100, 5300, 5810] if args.copilot else [5100, 5300]:
        with socket.socket() as probe:
            if probe.connect_ex(("127.0.0.1", port)) == 0:
                raise SystemExit(f"포트 {port} 사용 중. 기존 프로세스를 확인하세요.")
    next_cli = WEB / "node_modules/next/dist/bin/next"
    if not next_cli.exists():
        subprocess.run(
            [command("npm"), "ci", "--no-audit", "--no-fund"], cwd=WEB, check=True
        )
    projects = ["Mes.Api"] + (["Mes.Mcp"] if args.copilot else [])
    for project in projects:
        subprocess.run(
            [dotnet, "build", "src/backend/" + project, "-v", "q"], cwd=ROOT, check=True
        )
    if args.copilot:
        subprocess.run(["uv", "sync", "--locked"], cwd=args.copilot, check=True)

    def run(name):
        label = f"{scenarios[name]} · 시드 {args.seed}"
        run_demo(args, name, label, dotnet, node, next_cli)

    if args.check_all:
        check_scenarios(run)
    else:
        run(args.scenario)


def run_demo(args, scenario, label, dotnet, node, next_cli):
    # Next 개발 서버가 생성한 타입 경로만 종료 시 원래대로 돌린다.
    declaration = WEB / "next-env.d.ts"
    original = declaration.read_bytes() if declaration.exists() else None
    processes = []
    key = secrets.token_hex(32)

    def start(cmd, cwd, url, **options):
        env = {
            k: v
            for k, v in os.environ.items()
            if not k.upper().startswith(("MES_", "COPILOT_"))
        }
        process = subprocess.Popen(
            cmd, cwd=cwd, env={**env, **options}, start_new_session=os.name != "nt"
        )
        processes.append(process)
        for _ in range(120):
            if process.poll() is not None:
                break
            try:
                request(url)
                return
            except (URLError, TimeoutError):
                time.sleep(1)
        raise SystemExit(f"시작 실패. 포트와 위 로그를 확인하세요. {url}")

    def dll(name):
        return str(ROOT / "src/backend" / name / "bin/Debug/net8.0" / (name + ".dll"))

    try:
        start(
            [dotnet, dll("Mes.Api"), "--urls", API],
            ROOT / "src/backend/Mes.Api",
            API + "/health/ready",
            ASPNETCORE_ENVIRONMENT="Development",
            DOTNET_ENVIRONMENT="Development",
            Mes__Database__Provider="InMemory",
            Mes__Demo__Seed="true",
            Mes__Demo__Scenario=scenario,
            Mes__Demo__RandomSeed=str(args.seed),
            Mes__Auth__SigningKey=key,
            Mes__Cors__Origins__0=SITE,
            Mes__Cors__Origins__1="http://localhost:5300",
            Mes__Erp__BaseUrl="",
            Mes__Workers__Enabled="false",
        )
        token = login("sv.choi")
        if args.copilot:
            python = args.copilot.resolve() / (
                ".venv/Scripts/python.exe" if os.name == "nt" else ".venv/bin/python"
            )
            start(
                [
                    str(python),
                    "-m",
                    "uvicorn",
                    "scripts.local_demo:create_demo",
                    "--factory",
                    "--host",
                    "127.0.0.1",
                    "--port",
                    "5810",
                ],
                args.copilot,
                CHAT + "/readyz",
                COPILOT_JWT_SECRET=key,
                COPILOT_JWT_ISSUER="mes-formation",
                COPILOT_JWT_AUDIENCE="mes-formation",
                COPILOT_JWT_ROLE_CLAIM="http://schemas.microsoft.com/ws/2008/06/identity/claims/role",
                COPILOT_JWT_ROLE_MAP=json.dumps(
                    {
                        "Operator": "operator",
                        "Quality": "quality",
                        "Supervisor": "supervisor",
                        "Admin": "admin",
                    }
                ),
                COPILOT_MES_MCP_ENABLED="true",
                COPILOT_MES_MCP_COMMAND=dotnet,
                COPILOT_MES_MCP_ARGS=json.dumps([dll("Mes.Mcp")]),
                MES_API_URL=API,
                MES_MCP_TOKEN=token,
            )
        start(
            [node, str(next_cli), "dev", "-H", "127.0.0.1", "-p", "5300"],
            WEB,
            SITE + "/login",
            NEXT_PUBLIC_MEMORY_DEMO="true",
            NEXT_PUBLIC_DEMO_LABEL=label,
            NEXT_PUBLIC_MES_API=API,
            NEXT_PUBLIC_COPILOT_ENABLED=str(bool(args.copilot)).lower(),
            COPILOT_API_URL=CHAT if args.copilot else "",
            NEXT_TELEMETRY_DISABLED="1",
        )
        print(
            f"메모리 데모 {label} · {SITE}/login · sv.choi / op.park / qa.lee · 종료 Ctrl+C",
            flush=True,
        )
        if args.check or args.check_all:
            board = json.loads(request(API + "/api/v1/dashboard", token=token))
            quality = json.loads(request(API + "/api/v1/insights/defects", token=token))
            charger = next(e for e in board["equipment"] if e["id"] == "CHG-03")
            state = charger["state"]
            if charger["communicationStale"]:
                state = f"통신 지연 · 현재 상태 미확인 · 마지막 기록 {state}"
            if scenario != "mixed":
                delayed = [row["id"] for row in board["equipment"] if row["communicationStale"]]
                if delayed != (["CHG-03"] if scenario == "stale" else []):
                    raise SystemExit(f"통신 지연 설비 불일치 {label} · {delayed}")
                fault = scenario == "fault"
                spike = scenario == "spike"
                if (
                    quality["cells"] != 64
                    or quality["baselineCells"] != 64
                    or quality["ng"] != (17 if spike else 0)
                    or quality["isSpike"] != spike
                    or board["openAlarms"] != int(fault)
                    or charger["state"] != ("Alarm" if fault else "Running")
                    or charger["activeAlarms"] != int(fault)
                ):
                    raise SystemExit(f"시나리오 확인 실패: {label}")
                print(f"최근 64셀 중 NG {quality['ng']}개 · CHG-03 {state}")
            if args.copilot:
                raw = request(
                    SITE + "/api/copilot/chat",
                    {"question": "최근 24시간 불량 급증 현황 알려줘", "stream": True},
                    token,
                )
                defects = streamed_reply(raw)
                verify_defects(quality, defects)
                status = request(
                    SITE + "/api/copilot/chat",
                    {"question": "CHG-03 현재 상태 알려줘", "stream": True},
                    token,
                )
                equipment = streamed_reply(status)
                verify_equipment(charger, equipment)
                handover = request(
                    SITE + "/api/copilot/chat",
                    {"question": "CHG-03 교대 인수인계 작성해줘", "stream": True},
                    token,
                )
                verify_handover(streamed_reply(handover), equipment, defects)
                print("교대 인수인계 설비·품질 인용 확인 완료")
                print(f"설비 상태 대조 완료 CHG-03 {state} · 활성 알람 {charger['activeAlarms']}건")
                print(
                    f"현황판·채팅 대조 완료: 불량 {quality['ng']}/{quality['cells']}셀"
                )
                result = json.loads(
                    request(
                        CHAT + "/v1/chat",
                        {"question": "현재 교대 설비별 OEE 알려줘"},
                        token,
                    )
                )
                if (
                    not any(
                        t["name"] == "mes_oee" and t["ok"] for t in result["tool_calls"]
                    )
                    or not result["evidence"]
                ):
                    raise SystemExit("MES OEE 근거 조회 실패")
                for user, allowed in (("op.park", False), ("qa.lee", True)):
                    reply = json.loads(
                        request(
                            CHAT + "/v1/chat",
                            {"question": "CHG-03 용량 미달 8D 근본 원인"},
                            login(user),
                        )
                    )
                    if (
                        any("report_8d" in item["source"] for item in reply["evidence"])
                        != allowed
                    ):
                        raise SystemExit(f"{user} 문서 권한 확인 실패")
            print("로컬 데모 확인 완료")
            return
        while all(p.poll() is None for p in processes):
            time.sleep(1)
        raise SystemExit("서비스가 중단되었습니다. 위 로그를 확인하세요.")
    finally:
        for process in reversed(processes):
            if process.poll() is None:
                if os.name == "nt":
                    subprocess.run(
                        ["taskkill", "/T", "/F", "/PID", str(process.pid)], check=False
                    )
                else:
                    os.killpg(process.pid, signal.SIGTERM)
                try:
                    process.wait(timeout=8)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()

        if original and declaration.exists():
            generated = original.replace(b"./.next/types/", b"./.next-memory/types/")
            if generated != original and declaration.read_bytes() == generated:
                declaration.write_bytes(original)


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(0))
    try:
        main()
    except KeyboardInterrupt:
        pass
