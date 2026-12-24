import React, { lazy, Suspense, useCallback, useEffect, useRef, useState } from 'react';
import { ArrowLeft, Plug, X } from 'lucide-react';
import { savedCompanionKey } from '../../lib/companionKey';
import type { ProgrammerView } from './ProgrammerCard';
import { isApp } from '../../lib/core';
import { receive } from '../../lib/phoneKey';

const KeyScanner = lazy(() => import('./KeyScanner'));

export interface ServiceInfo {
  id: string; name: string; does: string; steps: string[]; keyUrl?: string | null; callbackUrl?: string | null;
  fields: { id: string; label: string }[];
  parts: { name: string; state: string; detail: string }[];
  hasSecrets: boolean; state: string; detail: string; loginUrl?: string | null;
}

const ALL = 'todos', BACKUP = 'copia';
const SITES: Record<string, string> = {
  google: 'https://drive.google.com', spotify: 'https://open.spotify.com', linkedin: 'https://www.linkedin.com', notion: 'https://www.notion.so', github: 'https://github.com',
};
// O Gemini entra pelo Antigravity, com a conta Google da pessoa e sem chave.
const WRITERS: Record<string, { name: string; does: string; site: string }> = {
  antigravity: { name: 'Gemini', does: 'Pesquisa, escreve documentos, gera imagens e programa. Entra pelo Antigravity, do Google.', site: 'https://gemini.google.com' },
  claude: { name: 'Claude', does: 'Pesquisa, escreve documentos e programa.', site: 'https://claude.ai' },
};
const STATES: Record<string, string> = {
  conectado: 'Conectado', incompleto: 'Conectado em parte. Entre de novo para liberar tudo.', 'aguardando login': 'Esperando você autorizar', conectando: 'Conectando...',
  erro: 'Não conectou', 'precisa de login': 'O acesso venceu. Entre de novo.', desconectado: '',
};

const waiting = (s: ServiceInfo) => s.state === 'conectando' || s.state === 'aguardando login';
const isToken = (s: ServiceInfo) => s.fields.some(f => f.id === 'token');
const ready = (s: ServiceInfo) => s.fields.length === 0 || s.hasSecrets;

type Act = (action: string) => Promise<{ ok: boolean; text: string }>;

/** Janela de serviços: um botão de entrar por conta. O login acontece no site do próprio serviço; aqui não se digita senha. */
export const ServicesPanel: React.FC<{ focus: string; programmer: ProgrammerView | null; onAct: Act; onClose: () => void }> = ({ focus, programmer, onAct, onClose }) => {
  const [services, setServices] = useState<ServiceInfo[] | null>(null);
  const [open, setOpen] = useState(focus);
  const [values, setValues] = useState<Record<string, string>>({});
  const [editing, setEditing] = useState(false);
  const [busy, setBusy] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [note, setNote] = useState<string | null>(null);
  const [scanning, setScanning] = useState(false);
  const login = useRef<{ tab: Window; id: string } | null>(null);

  const refresh = useCallback(async () => {
    try {
      const res = await fetch('/api/connections');
      const body = await res.json();
      if (!res.ok) throw new Error(body.error);
      setServices(body.services);
    } catch (e: any) { setError(e instanceof TypeError ? 'Sem conexão com o núcleo.' : e.message ?? String(e)); }
  }, []);

  useEffect(() => { refresh(); const t = setInterval(refresh, 1500); return () => clearInterval(t); }, [refresh]);
  useEffect(() => {
    const close = (e: KeyboardEvent) => { if (e.key === 'Escape') onClose(); };
    window.addEventListener('keydown', close);
    return () => window.removeEventListener('keydown', close);
  }, [onClose]);

  // A janela abre no clique (depois o navegador bloquearia) e vai para o login quando o endereço chega.
  useEffect(() => {
    const now = login.current;
    const s = now && services?.find(x => x.id === now.id);
    if (!now || !s) return;
    if (s.loginUrl && /^https?:/.test(s.loginUrl)) { now.tab.location.href = s.loginUrl; login.current = null; }
    else if (!waiting(s) && !busy) { now.tab.close(); login.current = null; }
  }, [services, busy]);

  const go = (id: string) => { setOpen(id); setValues({}); setEditing(false); setError(null); setNote(null); };

  const enter = async (s: ServiceInfo) => {
    if (!isToken(s) && !isApp) { // no aplicativo, quem abre o navegador é o Android
      const tab = window.open('', '_blank', 'popup,width=560,height=760');
      if (tab) { tab.opener = null; tab.document.body.textContent = 'Abrindo o login...'; login.current = { tab, id: s.id }; }
    }
    await send(s, 'POST');
  };

  const send = async (s: ServiceInfo, method: 'POST' | 'DELETE') => {
    setBusy(s.id); setError(null);
    try {
      const res = await fetch(`/api/connections/${s.id}`, method === 'POST' ? { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(values) } : { method });
      if (!res.ok) throw new Error((await res.json()).error ?? 'Não consegui conectar.');
      setValues({}); setEditing(false);
      await refresh();
    } catch (e: any) { login.current?.tab.close(); login.current = null; setError(e.message ?? String(e)); }
    finally { setBusy(''); }
  };

  const bring = async (pass: string) => {
    setScanning(false); setBusy('codigo'); setError(null); setNote('Guardando...');
    try { setNote(await receive(pass)); await refresh(); } catch (e: any) { setNote(null); setError(e.message ?? String(e)); } finally { setBusy(''); }
  };

  const enterWriter = async (id: string) => {
    setBusy(id); setNote(null);
    try { setNote((await onAct(`login:${id}`)).text); } catch { setError('Sem conexão com o núcleo.'); } finally { setBusy(''); }
  };

  const one = services?.find(s => s.id === open);
  const setup = !!one && one.fields.length > 0 && (!one.hasSecrets || editing);
  const far = !isApp && !['localhost', '127.0.0.1'].includes(window.location.hostname);

  return (
    <section className="hud-panel hud-setup-card hud-services-card" role="dialog" aria-labelledby="services-title">
      <button type="button" className="hud-card-close" onClick={onClose} aria-label="Fechar"><X size={16} aria-hidden /></button>
      <h2 id="services-title"><Plug size={18} aria-hidden /> {open === BACKUP ? 'Cópia de segurança' : one ? one.name : 'Serviços'}</h2>
      {open !== ALL && <button type="button" className="hud-services-back" onClick={() => go(ALL)}><ArrowLeft size={14} aria-hidden /> Todos os serviços</button>}
      {!services && !error && <p role="status">Carregando...</p>}

      {scanning && <Suspense fallback={<p>Abrindo a câmera...</p>}><KeyScanner onKey={p => void bring(p)} onCancel={() => setScanning(false)} /></Suspense>}
      {open === ALL && services && !scanning && <>
        {isApp && <button type="button" className="hud-wide-btn" disabled={!!busy} onClick={() => { setNote(null); setError(null); setScanning(true); }}>Trazer do computador</button>}
        <p className="hud-setup-note">Clique em entrar, autorize no site do serviço e pronto: fica guardado para as próximas vezes.</p>
        <ul className="hud-services">
          {services.map(s => (
            <li key={s.id}>
              <div>
                <strong>{s.name}</strong>
                <span>{STATES[s.state] || s.does}</span>
              </div>
              <div className="hud-services-actions">
                {SITES[s.id] && <a href={SITES[s.id]} target="_blank" rel="noopener noreferrer" aria-label={`Abrir o site: ${s.name}`}>Abrir</a>}
                {s.state === 'conectado' || !ready(s) || waiting(s)
                  ? <button type="button" className={s.state === 'conectado' ? 'hud-approval-no' : undefined} onClick={() => go(s.id)} aria-label={`${s.state === 'conectado' ? 'Ver' : 'Entrar'}: ${s.name}`}>{s.state === 'conectado' ? 'Ver' : 'Entrar'}</button>
                  : <button type="button" disabled={!!busy} onClick={() => { go(s.id); enter(s); }} aria-label={`Entrar: ${s.name}`}>Entrar</button>}
              </div>
            </li>
          ))}
          {!isApp && Object.entries(WRITERS).map(([id, w]) => {
            const p = programmer?.programmers.find(x => x.id === id);
            return (
              <li key={id}>
                <div><strong>{w.name}</strong><span>{p?.state === 'pronto' ? 'Conectado' : !p ? 'Abra o ajudante neste computador para usar.' : w.does}</span></div>
                <div className="hud-services-actions">
                  <a href={w.site} target="_blank" rel="noopener noreferrer" aria-label={`Abrir o site: ${w.name}`}>Abrir</a>
                  {p?.state === 'entrar' && <button type="button" disabled={!!busy} onClick={() => enterWriter(id)} aria-label={`Entrar: ${w.name}`}>Entrar</button>}
                  {p?.state === 'instalar' && /^https:/.test(p.detail) && <a href={p.detail} target="_blank" rel="noopener noreferrer">Instalar</a>}
                </div>
              </li>
            );
          })}
        </ul>
        {!isApp && <button type="button" className="hud-approval-no" onClick={() => go(BACKUP)}>Cópia de segurança</button>}
      </>}

      {open === BACKUP && <Backup />}

      {one && <>
        <p>{one.does}</p>
        {one.parts.length > 0 && one.state !== 'desconectado' && (
          <ul className="hud-code-files">{one.parts.map(p => <li key={p.name}><span>{p.name}</span><span title={p.detail}>{p.state === 'erro' ? p.detail || 'Não conectou' : p.state}</span></li>)}</ul>
        )}
        {one.parts.length === 0 && STATES[one.state] && <p role="status">{STATES[one.state]}{one.state === 'erro' ? '.' : ''}</p>}
        {(one.state === 'erro' || one.state === 'precisa de login') && one.parts.length === 0 && one.detail && <p role="alert" className="hud-setup-error">{one.detail}</p>}

        {(one.state !== 'conectado' || editing) && (
          <form onSubmit={e => { e.preventDefault(); enter(one); }}>
            {setup && <>
              {!isToken(one) && !one.hasSecrets && <p>Só na primeira vez: o {one.name} exige registrar o aplicativo. Depois, é um clique para sempre.</p>}
              <ol className="hud-connect-steps">{one.steps.map(s => <li key={s}>{s}</li>)}</ol>
              {one.keyUrl && <a href={one.keyUrl} target="_blank" rel="noopener noreferrer">Abrir a página do {one.name}</a>}
              {one.callbackUrl && <>
                <label htmlFor="callback-url">Endereço de retorno (copie)</label>
                <input id="callback-url" type="text" readOnly value={one.callbackUrl} onFocus={e => e.target.select()} />
              </>}
              {one.fields.map(f => <React.Fragment key={f.id}>
                <label htmlFor={`field-${f.id}`}>{f.label}{one.hasSecrets && ' (já salvo; preencha só para trocar)'}</label>
                <input id={`field-${f.id}`} type="password" autoComplete="off" value={values[f.id] ?? ''} disabled={!!busy} onChange={e => setValues(v => ({ ...v, [f.id]: e.target.value }))} />
              </React.Fragment>)}
            </>}
            {far && !isToken(one) && <p className="hud-setup-note">Faça este login no computador onde ela roda: o serviço devolve a resposta para ele.</p>}
            {one.loginUrl
              ? <a className="hud-connect-login" href={one.loginUrl} target="_blank" rel="noopener noreferrer">Abrir o login</a>
              : <button type="submit" disabled={!!busy || waiting(one) || !(one.hasSecrets || one.fields.every(f => (values[f.id] ?? '').trim()))}>{busy || waiting(one) ? 'Conectando...' : isToken(one) ? 'Conectar' : `Entrar com o ${one.name}`}</button>}
          </form>
        )}
        {one.fields.length > 0 && one.hasSecrets && !editing && !waiting(one) && <button type="button" className="hud-approval-no" onClick={() => setEditing(true)}>Trocar o registro</button>}{' '}
        {one.state !== 'desconectado' && <button type="button" className="hud-approval-no" onClick={() => send(one, 'DELETE')} disabled={!!busy}>{waiting(one) ? 'Cancelar' : 'Desconectar'}</button>}
      </>}
      {note && <p role="status">{note}</p>}
      {error && <p role="alert" className="hud-setup-error">{error}</p>}
    </section>
  );
};

const Backup: React.FC = () => {
  const [password, setPassword] = useState('');
  const [again, setAgain] = useState('');
  const [file, setFile] = useState<File | null>(null);
  const [restoring, setRestoring] = useState(false);
  const [busy, setBusy] = useState(false);
  const [reply, setReply] = useState<{ ok: boolean; text: string } | null>(null);
  const headers = { 'X-Ajudante': savedCompanionKey() ?? '' };

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!restoring && password !== again) return setReply({ ok: false, text: 'As duas senhas estão diferentes.' });
    setBusy(true); setReply(null);
    try {
      const form = new FormData();
      if (restoring) { form.append('password', password); form.append('file', file!); }
      const res = restoring ? await fetch('/api/backup/restaurar', { method: 'POST', headers, body: form })
        : await fetch('/api/backup', { method: 'POST', headers: { ...headers, 'Content-Type': 'application/json' }, body: JSON.stringify({ password }) });
      if (!res.ok) throw new Error((await res.json().catch(() => null))?.error ?? 'Não consegui.');
      if (restoring) setReply({ ok: true, text: (await res.json()).message });
      else {
        const url = URL.createObjectURL(await res.blob());
        const a = document.createElement('a');
        a.href = url; a.download = `sexta-feira-${new Date().toLocaleDateString('sv')}.backup`; a.click();
        setTimeout(() => URL.revokeObjectURL(url), 10_000);
        setReply({ ok: true, text: 'Cópia baixada. Guarde fora deste computador, no Drive ou num pen drive.' });
      }
      setPassword(''); setAgain('');
    } catch (err: any) { setReply({ ok: false, text: err instanceof TypeError ? 'Sem conexão com o núcleo.' : err.message }); }
    finally { setBusy(false); }
  };

  return <>
    <p>{restoring ? 'Traz de volta as contas conectadas, a memória, as conversas e as regras. O que existe agora fica guardado numa pasta à parte.'
      : 'Guarda num arquivo as contas conectadas, a memória, as conversas e as regras. Ele só abre com a sua senha. Se você esquecer a senha, ninguém recupera.'}</p>
    <form onSubmit={submit}>
      {restoring && <><label htmlFor="backup-file">Arquivo da cópia</label><input id="backup-file" type="file" accept=".backup" disabled={busy} onChange={e => setFile(e.target.files?.[0] ?? null)} /></>}
      <label htmlFor="backup-password">{restoring ? 'Senha da cópia' : 'Senha (10 letras ou mais)'}</label>
      <input id="backup-password" type="password" autoComplete={restoring ? 'current-password' : 'new-password'} minLength={10} required value={password} disabled={busy} onChange={e => setPassword(e.target.value)} />
      {!restoring && <><label htmlFor="backup-again">Repita a senha</label><input id="backup-again" type="password" autoComplete="new-password" minLength={10} required value={again} disabled={busy} onChange={e => setAgain(e.target.value)} /></>}
      <button type="submit" disabled={busy || password.length < 10 || (restoring && !file)}>{busy ? 'Só um instante...' : restoring ? 'Restaurar' : 'Baixar a cópia'}</button>
    </form>
    <button type="button" className="hud-approval-no" disabled={busy} onClick={() => { setRestoring(r => !r); setReply(null); setPassword(''); setAgain(''); }}>{restoring ? 'Fazer uma cópia' : 'Restaurar uma cópia'}</button>
    {reply && <p role={reply.ok ? 'status' : 'alert'} className={reply.ok ? undefined : 'hud-setup-error'}>{reply.text}</p>}
  </>;
};
