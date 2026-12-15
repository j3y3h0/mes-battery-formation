"use client";

import { useEffect, useRef, useState, type FormEvent } from "react";
import { expireSession } from "@/lib/api";
import { MesQueryError, historyFor, readAnswer, type Answer, type Evidence, type Turn } from "@/lib/copilot";
import styles from "./Copilot.module.css";

function EvidenceTime({ item }: { item: Evidence }) {
  if (!item.as_of) return null;
  const label = item.id.startsWith("mes:equipment_status#") ? "현황판 조회" :
    item.id.startsWith("mes:defect_spike#") ? "품질 집계 종료" : null;
  if (!label) return null;
  const local = new Date(Date.parse(item.as_of) + 9 * 3600_000).toISOString().slice(0, 19).replace("T", " ");
  return <div className="muted small">{label} <time dateTime={item.as_of}>{local} KST</time></div>;
}

export function ResponseText({ answer, evidence }: Answer) {
  const [selected, setSelected] = useState("");
  const source = evidence.find(e => e.id === selected);
  return <>
    <div className={styles.text}>
      {answer.split(/(\[근거:\s*[^\]]+\])/g).map((part, index) => {
        const group = part.match(/^\[근거:\s*([^\]]+)\]$/);
        if (!group) return part;
        return group[1].split(",").map((value, position) => {
          const id = value.trim();
          if (!evidence.some(e => e.id === id)) return `[근거: ${id}]`;
          return <button key={`${index}-${position}`} className={styles.citation} aria-expanded={selected === id}
            onClick={() => setSelected(selected === id ? "" : id)}>[근거: {id}]</button>;
        });
      })}
    </div>
    {source && <section className={styles.source} aria-label="근거 원문">
      <strong>{source.source}</strong>
      <EvidenceTime item={source} />
      <div className={styles.text}>{source.text}</div>
    </section>}
    {evidence.length > 0 && <details>
      <summary>전체 근거 {evidence.length}건</summary>
      {evidence.map(e => <div className={styles.source} key={e.id}>
        <strong>{e.id} · {e.source}</strong>
        <EvidenceTime item={e} />
        <div className={styles.text}>{e.text}</div>
      </div>)}
    </details>}
  </>;
}

export function Copilot({ token }: { token: string }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const log = useRef<HTMLDivElement>(null);
  const active = useRef<AbortController | null>(null);
  const [turns, setTurns] = useState<Turn[]>([]);
  const [draft, setDraft] = useState("");
  const [pending, setPending] = useState("");
  const [partial, setPartial] = useState("");
  const [error, setError] = useState("");

  useEffect(() => () => active.current?.abort(), []);
  useEffect(() => {
    if (log.current) log.current.scrollTop = log.current.scrollHeight;
  }, [pending, partial, turns, error]);

  async function send(event: FormEvent) {
    event.preventDefault();
    const question = draft.trim();
    if (!question || active.current) return;
    const controller = new AbortController();
    active.current = controller;
    setError("");
    setPending(question);
    setPartial("");
    setDraft("");
    try {
      const response = await fetch("/api/copilot/chat", {
        method: "POST",
        headers: { Authorization: "Bearer " + token, "Content-Type": "application/json" },
        body: JSON.stringify({ question, history: historyFor(turns), stream: true }),
        signal: controller.signal,
      });
      if (!response.ok || !response.body) {
        if (response.status === 401) expireSession(token);
        setError(response.status === 401 ? "인증에 실패했습니다. 다시 로그인해 주세요." :
          response.status === 403 ? "이 계정에는 Copilot 사용 권한이 없습니다." :
          "Copilot에 연결할 수 없습니다. 서버 설정과 연결을 확인해 주세요.");
        setDraft(question);
        return;
      }
      const result = await readAnswer(response.body, text => setPartial(previous => previous + text));
      setTurns(previous => [...previous, { question, ...result }]);
    } catch (cause) {
      setDraft(question);
      if (!controller.signal.aborted) setError(cause instanceof MesQueryError ? cause.message : "답변을 받지 못했습니다. 질문을 다시 보내 주세요.");
    } finally {
      active.current = null;
      setPending("");
      setPartial("");
    }
  }

  return <>
    <button className={styles.launch} aria-haspopup="dialog" onClick={() => dialog.current?.showModal()}>
      <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden="true">
        <path d="M4 4h16v13H9l-5 4zM8 9h8M8 13h5" strokeLinejoin="round" />
      </svg> Copilot
    </button>
    <dialog className={styles.panel} ref={dialog} aria-labelledby="copilot-title" onClose={() => active.current?.abort()}>
      <header>
        <h2 id="copilot-title">MES Copilot</h2>
        <button onClick={() => { setTurns([]); setDraft(""); setError(""); }} disabled={!!pending}>새 대화</button>
        <button onClick={() => dialog.current?.close()}>닫기</button>
      </header>
      <div ref={log} className={styles.log}>
        {!turns.length && !pending && <div className={styles.starters}>
          <h3>어떤 내용을 확인할까요?</h3>
          <p>설비 현황과 작업 절차를 조회합니다. 답변의 근거를 누르면 원문을 볼 수 있습니다.</p>
          {["CHG-03 교대 인수인계 작성해줘", "CHG-03 현재 상태 알려줘", "현재 교대 설비별 OEE 알려줘", "프로브 접촉 불량 조치 절차는?", "최근 비가동 1위 사유가 뭐야?"].map(q =>
            <button key={q} onClick={() => setDraft(q)}>{q}</button>)}
        </div>}
        {turns.map((turn, i) => <article key={i}>
          <p className={styles.question}>{turn.question}</p>
          <ResponseText {...turn} />
        </article>)}
        {pending && <><p className={styles.question}>{pending}</p>
          <div className={styles.text}>{partial || "근거를 확인하고 있습니다…"}</div></>}
        {error && <p role="alert">{error}</p>}
        <span className={styles.sr} role="status">{pending ? "답변 생성 중" : turns.length ? "답변 완료" : ""}</span>
      </div>
      <form onSubmit={send}>
        <textarea aria-label="Copilot 질문" placeholder="현장 질문을 입력하세요" value={draft} rows={2}
          maxLength={2000} disabled={!!pending} onChange={e => setDraft(e.target.value)} />
        {pending ? <button type="button" onClick={() => active.current?.abort()}>중지</button> :
          <button className="primary" disabled={!draft.trim()}>전송</button>}
      </form>
    </dialog>
  </>;
}
