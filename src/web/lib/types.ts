// API DTO (Mes.Api / Mes.Application 과 같은 모양, camelCase). docs/API.md 참고.
export type Session = { token: string; userId: string; roles: string[]; permissions: string[]; expiresAt: string };

export type EquipmentBoard = {
  id: string; name: string; type: string; state: string; since: string; inState: string;
  loadedRecipe: string | null; cycleCount: number; activeAlarms: number; downtimeNeedingReason: number; communicationStale: boolean;
};
export type Dashboard = {
  at: string; equipment: EquipmentBoard[]; wipCells: number; onHoldCells: number; openAlarms: number;
  downtimeNeedingReason: number; overdueDowntimeReasons: number; outboxUnsent: number; outboxDeadLetter: number;
};
/** 디지털 트윈(B-5). location: 설비 ID·"BUFFER", null 이면 입고만 되고 배치 전. */
export type TwinTray = {
  trayId: string; location: string | null; cells: number; inProcess: number; onHold: number; nextOperation: string | null; workOrderNo: string | null;
};
export type Twin = { at: string; equipment: EquipmentBoard[]; trays: TwinTray[] };
export type WorkOrder = {
  no: string; source: string; erpOrderNo: string | null; parentNo: string | null; itemCode: string; lineCode: string;
  plannedQty: number; goodQty: number; defectQty: number; dueDate: string; status: string; createdAt: string;
  startedAt: string | null; completedAt: string | null; allowedActions: string[];
};
export type Paged<T> = { items: T[]; total: number; page: number; pageSize: number };
export type CellSummary = {
  cellId: string; workOrderNo: string; status: string; nextOperation: string | null; isOnHold: boolean; holdReason: string | null;
  grade: string | null; gradingCriteriaVersion: string | null; reworkCount: number; currentTrayId: string | null;
};
export type TraceStep = {
  operationCode: string; equipmentId: string | null; trayId: string | null; slot: number | null; recipeCode: string | null;
  recipeVersion: number | null; startedAt: string; completedAt: string | null; result: string | null;
};
export type CellTrace = {
  cell: CellSummary; steps: TraceStep[];
  measurement: { capacityAh: number | null; ocv0V: number | null; ocv1V: number | null; irMilliOhm: number | null; pointCount: number } | null;
  formationTrayMates: string[];
};
export type Oee = {
  equipmentId: string; shiftKey: string; from: string; to: string; plannedMinutes: number; downtimeMinutes: number; runMinutes: number;
  total: number; good: number; availability: number; performance: number; quality: number; oee: number; warnings: string[];
};
export type SpcPoint = { at: string; mean: number; range: number; signals: string | null };
export type SpcChart = {
  code: string; measure: string; equipmentId: string; subgroupSize: number; centerX: number | null; uclX: number | null; lclX: number | null;
  centerR: number | null; uclR: number | null; points: SpcPoint[];
};
/** 공정능력(B-1). cp·cpk = 군내 σ(R̄/d2), pp·ppk = 전체 σ. 부분군이 모자라면 지수는 null. */
export type Capability = {
  code: string; measure: string; subgroups: number; n: number; lsl: number | null; usl: number | null; specBasis: string;
  mean: number | null; sigmaWithin: number | null; sigmaOverall: number | null;
  cp: number | null; cpk: number | null; pp: number | null; ppk: number | null;
  a2Adjusted: number | null; normalityRejected: boolean; warnings: string[];
  bins: { lower: number; upper: number; count: number }[];
};
export type HoldRecommendation = {
  id: string; characteristicCode: string; source: string | null; rule: string; description: string; firstAt: string; at: string;
  status: string; affectedCells: number; decidedBy: string | null;
};
export type ParetoItem = { key: string; name: string; minutes: number; count: number; cumulativeRatio: number };
export type Downtime = {
  id: string; equipmentId: string; cause: string; startedAt: string; endedAt: string | null; dueAt: string; durationMinutes: number;
  reasonCode: string | null; isPlanned: boolean; isMicroStop: boolean; isOverdue: boolean; recordedBy: string | null; comment: string | null;
};
export type ReasonCode = { code: string; groupCode: string; name: string; category: string; isPlanned: boolean };
export type Alarm = {
  id: string; equipmentId: string; code: string; severity: string; description: string; state: string; raisedAt: string;
  lastOccurredAt: string; count: number; acknowledgedBy: string | null; actionNote: string | null; childCount: number;
};
export type RecipeParameter = { name: string; unit: string; target: number; lower: number; upper: number };
export type RecipeVersion = {
  version: number; status: string; createdBy: string; createdAt: string; changeNote: string; approvedBy: string | null;
  approvedAt: string | null; rejectReason: string | null; parameters: RecipeParameter[];
};
export type Recipe = { code: string; operationCode: string; itemCode: string; activeVersion: number | null; versions: RecipeVersion[] };
export type Audit = {
  id: number; at: string; actor: string; entityType: string; entityKey: string; action: string; changedFields: string;
  beforeJson: string | null; afterJson: string | null; reason: string | null;
};
export type OutboxMessage = {
  id: string; seq: number; type: string; messageKey: string; orderingKey: string | null; status: string; attempts: number; createdAt: string;
  nextAttemptAt: string | null; sentAt: string | null; ackStatus: string | null; ackErrorCode: string | null; lastError: string | null; blockedBy: string | null;
};
export type OutboxStats = { pending: number; failed: number; deadLetter: number; sent: number; resolved: number; oldestUnsentAge: string | null };
export type ReconciliationLine = { itemCode: string; location: string; mesQty: number; erpQty: number; inFlightQty: number; unexplainedQty: number; status: string };
export type Reconciliation = { runAt: string; ok: number; inFlight: number; mismatch: number; lines: ReconciliationLine[] };
export type DemoUser = { userId: string; name: string; roles: string[] };
export type TerminalStatus = {
  terminalId: string; lineCode: string; equipmentId: string | null; description: string; configVersion: number; version: string | null;
  lastSeenAt: string | null; userId: string | null; decision: string | null; isOnLatest: boolean; isActive: boolean; configPending: boolean;
};
export type TerminalFleetStats = {
  registered: number; active: number; onLatest: number; outdated: number; requiredUpdate: number; outdatedRatio: number | null;
  latestVersion: string; latestRolloutPercent: number; minimumVersion: string; configPending: number;
};
export type TerminalRelease = {
  version: string; isLatest: boolean; isMinimum: boolean; isWithdrawn: boolean; rolloutPercent: number; downloadUrl: string; sha256: string | null;
  releaseNotes: string; releasedAt: string; installed: number;
};
