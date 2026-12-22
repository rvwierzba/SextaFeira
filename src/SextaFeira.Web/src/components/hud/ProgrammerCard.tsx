import React, { useState } from 'react';
import { Code2, X } from 'lucide-react';

export interface ProgrammerInfo { id: string; name: string; state: 'pronto' | 'entrar' | 'instalar'; detail: string; }
export interface CodeResult {
  jobId: string; programmer: string; request: string; ok: boolean; summary: string;
  files: { path: string; kind: string; added: number; removed: number }[];
  checksPassed: boolean | null; warning: string | null; diff: string; applied: boolean; saved: boolean; pending: number;
}
export interface ProgrammerView { connected: boolean; programmers: ProgrammerInfo[]; phase: string | null; result: CodeResult | null; setup: boolean; }

type Act = (action: string) => Promise<{ ok: boolean; text: string }>;

/** Mudança de código feita por um programador de IA: o andamento, o que mudou e o que fazer com isso. */
export const ProgrammerCard: React.FC<{ view: ProgrammerView; onAct: Act; onClose: () => void }> = ({ view, onAct, onClose }) => {
  const [busy, setBusy] = useState(false);
  const [reply, setReply] = useState<{ ok: boolean; text: string } | null>(null);
  const { result, phase } = view;
  const name = (id: string) => view.programmers.find(p => p.id === id)?.name ?? id;

  const act = async (action: string) => {
    setBusy(true); setReply(null);
    try { setReply(await onAct(action)); }
    catch { setReply({ ok: false, text: 'Sem conexão com o núcleo. Tente de novo.' }); }
    finally { setBusy(false); }
  };

  const setup = view.setup && !phase;
  const pending = !!result && result.pending > 0;
  return (
    <section className="hud-panel hud-setup-card hud-code-card" role="dialog" aria-labelledby="code-title">
      <button type="button" className="hud-card-close" onClick={onClose} aria-label="Fechar"><X size={16} aria-hidden /></button>
      <h2 id="code-title"><Code2 size={18} aria-hidden /> {setup ? 'Programadores de IA' : phase ? 'Mudando o código' : 'Mudança no código'}</h2>

      {setup && (
        <ul className="hud-code-people">
          {!view.connected && <li>O ajudante está fechado. Abra-o no computador, na pasta do projeto.</li>}
          {view.programmers.map(p => (
            <li key={p.id}>
              <span>{p.name}: {p.state === 'pronto' ? 'pronto para usar' : p.state === 'entrar' ? 'falta entrar na sua conta' : 'não está instalado'}</span>
              {p.state === 'entrar' && <button type="button" disabled={busy} onClick={() => act(`login:${p.id}`)}>Entrar no {p.name}</button>}
              {p.state === 'instalar' && /^https:/.test(p.detail) && <a href={p.detail} target="_blank" rel="noopener noreferrer">Como instalar</a>}
            </li>
          ))}
        </ul>
      )}

      {!setup && phase && <>
        <p role="status">Agora: {phase}.</p>
        <p className="hud-setup-note">Pode continuar conversando. Eu aviso quando terminar.</p>
        <button type="button" className="hud-approval-no" disabled={busy} onClick={() => act('undo')}>Parar e deixar como estava</button>
      </>}

      {!setup && !phase && result && <>
        <p>{result.summary}</p>
        {result.warning && <p role="alert" className="hud-setup-error">{result.warning}</p>}
        {result.files.length > 0 && <>
          <p className={result.checksPassed === false ? 'hud-setup-error' : 'hud-setup-note'}>
            Feito com o {name(result.programmer)}. {result.checksPassed === true ? 'Os testes passaram.' : result.checksPassed === false ? 'Os testes ainda falham.' : 'Sem testes para esta mudança.'}
            {result.applied && ' Já está valendo.'}{result.saved && ' Já está no GitHub.'}
          </p>
          <ul className="hud-code-files">
            {result.files.map(f => <li key={f.path}><span>{f.path}{f.kind !== 'mudou' && ` (${f.kind})`}</span><span className="hud-code-count">+{f.added} −{f.removed}</span></li>)}
          </ul>
          <details><summary>Ver as linhas mudadas</summary><pre tabIndex={0}>{result.diff}</pre></details>
        </>}
        {pending && result.pending > result.files.length && <p className="hud-setup-note">Com as mudanças anteriores, são {result.pending} arquivos ainda não salvos.</p>}
        {pending && (
          <div className="hud-code-actions">
            {!result.applied && <button type="button" disabled={busy} onClick={() => act('apply')}>Aplicar</button>}
            <button type="button" disabled={busy} onClick={() => act('save')}>Salvar no GitHub</button>
            <button type="button" className="hud-approval-no" disabled={busy} onClick={() => act('undo')}>Desfazer</button>
          </div>
        )}
      </>}
      {!setup && !phase && !result && <p>Nenhuma mudança no código por enquanto.</p>}
      {busy && <p role="status">Só um instante...</p>}
      {reply && <p role={reply.ok ? 'status' : 'alert'} className={reply.ok ? undefined : 'hud-setup-error'}>{reply.text}</p>}
    </section>
  );
};
