/** 메뉴는 서버가 준 권한 목록(/auth/me, 역할-권한 표에서 생성)으로만 거른다 — 화면 판단은 보조, 서버가 최종. */
export type MenuItem = { href: string; label: string; permission: string };

export const MENU: MenuItem[] = [
  { href: "/", label: "현황판", permission: "ViewDashboard" },
  { href: "/twin", label: "디지털 트윈", permission: "ViewDashboard" },
  { href: "/equipment", label: "설비", permission: "ViewDashboard" },
  { href: "/work-orders", label: "작업지시", permission: "ViewDashboard" },
  { href: "/trace", label: "역추적", permission: "ViewDashboard" },
  { href: "/performance", label: "OEE·SPC·파레토", permission: "ViewDashboard" },
  { href: "/alarms", label: "알람", permission: "ViewDashboard" },
  { href: "/downtime", label: "비가동", permission: "ViewDashboard" },
  { href: "/recipes", label: "레시피 승인", permission: "ViewDashboard" },
  { href: "/audit", label: "감사", permission: "ViewAudit" },
  { href: "/erp", label: "ERP 모니터", permission: "ManageIntegration" },
  { href: "/terminals", label: "단말 배포", permission: "ManageTerminals" },
];

export const visibleMenu = (permissions: readonly string[]) => MENU.filter((m) => permissions.includes(m.permission));
export const can = (permissions: readonly string[] | undefined, p: string) => !!permissions?.includes(p);
