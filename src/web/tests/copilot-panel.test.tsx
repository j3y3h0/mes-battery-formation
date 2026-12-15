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
