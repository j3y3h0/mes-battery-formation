import { fireEvent, render } from "@testing-library/react";
import { expect, it } from "vitest";
import { ResponseText } from "@/components/Copilot";

it("한 문장에 함께 인용된 MES와 문서 근거를 각각 열고 닫는다", () => {
  const view = render(<ResponseText answer="조회 결과 [근거: mes:oee#0, doc:aaa]" evidence={[
    { id: "mes:oee#0", source: "GET /oee", text: "가동률" },
    { id: "doc:aaa", source: "sop.md", text: "점검 기준" },
  ]} />);
  fireEvent.click(view.getByRole("button", { name: "[근거: mes:oee#0]" }));
  expect(view.getByRole("region").textContent).toContain("가동률");
  const doc = view.getByRole("button", { name: "[근거: doc:aaa]" });
  fireEvent.click(doc);
  expect(view.getByRole("region").textContent).toContain("점검 기준");
  fireEvent.click(doc);
  expect(view.queryByRole("region")).toBeNull();
});

it("근거마다 기준 시각의 의미와 한국 날짜를 구분한다", () => {
  const view = render(<ResponseText answer="[근거: mes:equipment_status#0, mes:defect_spike#0]" evidence={[
    { id: "mes:equipment_status#0", source: "현황판", text: "통신 지연", as_of: "2026-12-31T16:00:05Z" },
    { id: "mes:defect_spike#0", source: "품질", text: "집계", as_of: "2026-12-31T23:30:00+09:00" },
  ]} />);
  fireEvent.click(view.getByRole("button", { name: "[근거: mes:equipment_status#0]" }));
  expect(view.getByRole("region").textContent).toContain("현황판 조회 2027-01-01 01:00:05 KST");
  fireEvent.click(view.getByRole("button", { name: "[근거: mes:defect_spike#0]" }));
  expect(view.getByRole("region").textContent).toContain("품질 집계 종료 2026-12-31 23:30:00 KST");
});

it("클립보드 접근이 거부되면 직접 선택할 수 있는 읽기 전용 보고서를 제공한다", async () => {
  const view = render(<ResponseText answer={"교대 인수인계 초안\n설비 상태 조회 실패\n품질 [근거: mes:defect_spike#0]"} evidence={[
    { id: "mes:defect_spike#0", source: "GET /defects", text: "품질 집계" },
  ]} />);
  fireEvent.click(view.getByRole("button", { name: "초안 복사" }));
  const field = await view.findByRole("textbox", { name: "직접 복사할 초안" }) as HTMLTextAreaElement;
  expect(field.readOnly).toBe(true);
  expect(field.value).toContain("설비 상태 조회 실패");
  expect(field.value).toContain("GET /defects");
  field.focus();
  expect(field.selectionEnd - field.selectionStart).toBe(field.value.length);
});
