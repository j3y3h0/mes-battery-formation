"""실행 명령: python -m unittest discover -s tests -p test_demo_consistency.py"""

import json
import unittest
from contextlib import redirect_stderr, redirect_stdout
from io import StringIO

from scripts.local_demo import (
    check_scenarios,
    streamed_reply,
    verify_defects,
    verify_equipment,
    verify_handover,
)


class ConsistencyTests(unittest.TestCase):
    def setUp(self):
        self.quality = {
            "cells": 64,
            "ng": 17,
            "candidates": [
                {"dimension": "설비", "value": "CHG-03", "ng": 16, "cells": 32}
            ],
            "sentences": [
                {
                    "text": "NG 율 26.6%(17/64).",
                    "evidence": [{"key": "NG", "value": "17"}],
                },
                {
                    "text": "설비 CHG-03: NG 율 50.0%(16/32).",
                    "evidence": [{"key": "설비", "value": "CHG-03"}],
                },
            ],
        }
        self.reply = {
            "guard": {"passed": True},
            "fallback_used": False,
            "tool_calls": [{"name": "mes_defect_spike", "ok": True}],
            "answer": "(데모 모델: 테스트)\n- NG 율 26.6%(17/64); (근거: NG=17) [근거: mes:defect_spike#0]\n"
            "- 설비 CHG-03: NG 율 50.0%(16/32); (근거: 설비=CHG-03) [근거: mes:defect_spike#1]",
            "evidence": [
                {
                    "source": "GET /api/v1/insights/defects",
                    "id": "mes:defect_spike#0",
                    "text": "NG 율 26.6%(17/64). (근거: NG=17)",
                },
                {
                    "source": "GET /api/v1/insights/defects",
                    "id": "mes:defect_spike#1",
                    "text": "설비 CHG-03: NG 율 50.0%(16/32). (근거: 설비=CHG-03)",
                },
            ],
        }

    def test_stream_and_evidence(self):
        token = json.dumps({"text": self.reply["answer"]})
        raw = f"event: token\ndata: {token}\n\nevent: done\ndata: {json.dumps(self.reply)}\n\n"
        verify_defects(self.quality, streamed_reply(raw.encode()))
        with self.assertRaises(ValueError):
            streamed_reply(raw.replace("17/64", "18/64", 1).encode())

    def test_wrong_dashboard_total(self):
        with self.assertRaises(ValueError):
            verify_defects({**self.quality, "ng": 18}, self.reply)

    def test_wrong_equipment(self):
        self.quality["candidates"][0]["value"] = "CHG-04"
        with self.assertRaises(ValueError):
            verify_defects(self.quality, self.reply)

    def test_wrong_answer_or_citation(self):
        for old, new in [("17/64", "7/64"), ("CHG-03", "CHG-01"), ("#1", "#0")]:
            bad = self.reply["answer"].replace(old, new)
            with self.assertRaises(ValueError):
                verify_defects(self.quality, {**self.reply, "answer": bad})

    def test_wrong_source_or_period(self):
        self.reply["evidence"][0]["source"] += "?from=2026-01-01"
        with self.assertRaises(ValueError):
            verify_defects(self.quality, self.reply)

    def test_fallback_and_guard(self):
        for bad in [
            {"fallback_used": True},
            {"guard": {"passed": False}},
            {"tool_calls": []},
        ]:
            with self.assertRaises(ValueError):
                verify_defects(self.quality, {**self.reply, **bad})

    def test_status_must_match_one_dashboard_row(self):
        row = dict(id="CHG-03", state="Alarm", activeAlarms=1, communicationStale=False)
        key = "mes:equipment_status#0"
        text = (
            "설비 CHG-03 현황판 상태 Alarm, 활성 알람 1건, 통신 지연 없음. "
            "(근거: 설비=CHG-03, 상태=Alarm, 활성 알람=1, 통신 지연=없음)"
        )
        reply = {
            **self.reply,
            "tool_calls": [{"name": "mes_equipment_status", "ok": True}],
            "evidence": [{"id": key, "source": "GET /api/v1/dashboard", "text": text}],
            "answer": f"(데모 모델: 검증)\n- {text.replace('. ', '; ')} [근거: {key}]",
        }
        verify_equipment(row, reply)
        for change in [
            {"id": "CHG-01"}, {"state": "Running"},
            {"activeAlarms": 0}, {"communicationStale": True},
        ]:
            with self.subTest(change=change), self.assertRaises(ValueError):
                verify_equipment({**row, **change}, reply)

    def test_handover_preserves_sources_and_scope(self):
        row = {"id": "mes:equipment_status#0", "text": "설비 CHG-03 상태 Alarm.", "source": "GET /api/v1/dashboard"}
        row["as_of"] = "2026-12-01T10:00:00+09:00"
        self.reply["evidence"][0]["as_of"] = "2026-12-01T01:00:00Z"
        status = {"evidence": [row]}
        reply = {
            **self.reply,
            "evidence": [{**row, "as_of": "2026-12-01T01:00:01Z"}, *self.reply["evidence"]],
            "answer": "교대 인수인계 초안\n"
            "- 지정 설비 현재 상태 · 설비 CHG-03 상태 Alarm [근거: mes:equipment_status#0]\n"
            "- 전체 라인 최근 하루 품질 · NG 율 26.6%(17/64) [근거: mes:defect_spike#0]",
        }
        verify_handover(reply, status, self.reply)
        for key, value in [
            ("answer", reply["answer"].replace("전체 라인", "지정 설비")),
            ("answer", reply["answer"].replace("17/64", "2/64")),
            ("evidence", self.reply["evidence"]),
            ("evidence", [{**row, "as_of": "2026-12-01T00:59:00Z"}, *self.reply["evidence"]]),
            ("evidence", [{**row, "as_of": None}, *self.reply["evidence"]]),
            ("evidence", [{**row, "as_of": "2026-12-01T01:00:02"}, *self.reply["evidence"]]),
        ]:
            with self.assertRaises(ValueError):
                verify_handover({**reply, key: value}, status, self.reply)


class ScenarioTests(unittest.TestCase):
    def test_order_and_success(self):
        visited = []
        with redirect_stdout(StringIO()) as log:
            check_scenarios(visited.append)
        self.assertEqual(visited, ["normal", "spike", "fault", "stale"])
        self.assertIn("4개 모두 통과", log.getvalue())

    def test_failures_do_not_hide_later_results(self):
        visited = []

        def run(name):
            visited.append(name)
            if name == "normal":
                raise SystemExit("시작 실패")
            if name == "fault":
                raise ValueError("인용 불일치")

        with redirect_stdout(StringIO()) as log, redirect_stderr(StringIO()) as errors:
            with self.assertRaisesRegex(SystemExit, "normal, fault"):
                check_scenarios(run)
        self.assertEqual(visited, ["normal", "spike", "fault", "stale"])
        self.assertIn("[spike] 통과", log.getvalue())
        self.assertIn("[stale] 통과", log.getvalue())
        self.assertIn("시작 실패", errors.getvalue())
        self.assertIn("인용 불일치", errors.getvalue())

    def test_shutdown_does_not_launch_next_scenario(self):
        visited = []

        def stop(name):
            visited.append(name)
            raise SystemExit(0)

        with redirect_stdout(StringIO()), self.assertRaises(SystemExit):
            check_scenarios(stop)
        self.assertEqual(visited, ["normal"])
