import { expect, it } from "vitest";
import { handoverReport } from "@/lib/handover";

const equipment = { id: "mes:equipment_status#0", source: "GET /dashboard", text: "마지막 기록 Running", as_of: "2026-12-31T16:00:05Z" };
const quality = { id: "mes:defect_spike#0", source: "GET /defects", text: "0/64", as_of: "2027-01-01T01:00:12+09:00" };
const answer = "교대 인수인계 초안\n- 현재 상태 미확인 [근거: mes:equipment_status#0]\n- 품질 [근거: mes:defect_spike#0]";

it("인용된 원문만 순서대로 한 번씩 표시하고 경고와 한국 시각을 보존한다", () => {
  const report = handoverReport({
    answer: answer + "\n[근거: mes:equipment_status#0, mes:defect_spike#0]",
    evidence: [quality, { id: "doc:extra", source: "기타", text: "참고 자료" }, equipment],
  });
  expect(report).toContain(answer);
  expect(report).toContain("현황판 조회 2027-01-01 01:00:05 KST\n마지막 기록 Running");
  expect(report).toContain("품질 집계 종료 2027-01-01 01:00:12 KST\n0/64");
  expect(report?.match(/GET \/\w+/g)).toEqual(["GET /dashboard", "GET /defects"]);
  expect(report).not.toContain("참고 자료");
});

it("부분 실패와 시각 누락은 명시하고 수치를 보충하지 않는다", () => {
  const partial = "교대 인수인계 초안\n- 설비 상태 조회 실패 · 별도 확인 필요\n- 품질 [근거: mes:defect_spike#0]";
  const report = handoverReport({ answer: partial, evidence: [{ ...quality, as_of: undefined }] });
  expect(report).toContain(partial);
  expect(report).toContain("기준 시각 미제공");
  expect(report).not.toContain("Running");
});

it("일반 답변이나 근거가 없거나 모호한 초안은 제외한다", () => {
  expect(handoverReport({ answer: "설비 정보 [근거: mes:defect_spike#0]", evidence: [quality] })).toBeNull();
  expect(handoverReport({ answer: "교대 인수인계 초안\n조회 실패", evidence: [] })).toBeNull();
  expect(handoverReport({ answer, evidence: [equipment] })).toBeNull();
  expect(handoverReport({ answer, evidence: [equipment, equipment, quality] })).toBeNull();
});
