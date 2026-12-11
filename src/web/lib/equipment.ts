/** 설비 상태 → 표시. 상태색은 '상태' 전용(계열색과 섞지 않음), 항상 아이콘+글자와 함께(색만으로 의미 전달 금지). */
export type Tone = "good" | "warning" | "serious" | "critical" | "neutral";
export type StateMeta = { label: string; tone: Tone; icon: string };

const STATES: Record<string, StateMeta> = {
  Running: { label: "가동", tone: "good", icon: "▶" },
  Idle: { label: "대기", tone: "neutral", icon: "Ⅱ" },
  Completed: { label: "배출 대기", tone: "warning", icon: "⏏" },
  Alarm: { label: "알람 정지", tone: "critical", icon: "!" },
  Maintenance: { label: "정비", tone: "warning", icon: "⚙" },
  Offline: { label: "통신 두절", tone: "serious", icon: "×" },
};

export function stateMeta(state: string): StateMeta {
  return STATES[state] ?? { label: state, tone: "neutral", icon: "?" };
}

const TYPES: Record<string, string> = {
  Charger: "충방전기", AgingRack: "에이징 랙", OcvIr: "OCV/IR", Grader: "선별기", External: "외부 공정",
};
export const typeLabel = (t: string) => TYPES[t] ?? t;

const WO: Record<string, string> = {
  Planned: "계획", Released: "확정", InProgress: "진행", Completed: "완료", Closed: "마감", Cancelled: "취소",
};
export const workOrderLabel = (s: string) => WO[s] ?? s;
const ACTIONS: Record<string, string> = {
  Release: "확정", Start: "시작", Complete: "완료", Reopen: "재개", Close: "마감", Cancel: "취소", Split: "분할",
};
export const actionLabel = (a: string) => ACTIONS[a] ?? a;

export const severityTone = (s: string): Tone => (s === "Critical" ? "critical" : s === "Warning" ? "warning" : "neutral");
