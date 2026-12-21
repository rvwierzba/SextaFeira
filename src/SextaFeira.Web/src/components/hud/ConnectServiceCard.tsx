import React, { useCallback, useEffect, useState } from 'react';
import { Plug, X } from 'lucide-react';

export interface ServiceInfo {
  id: string; name: string; does: string; steps: string[]; keyUrl?: string | null;
  fields: { id: string; label: string }[];
  hasSecrets: boolean; state: string; detail: string; loginUrl?: string | null;
}

/** Conecta um serviço externo. As chaves vão direto daqui para o núcleo: não passam pela conversa nem pelo modelo de IA. */
export const ConnectServiceCard: React.FC<{ serviceId: string; onClose: () => void }> = ({ serviceId, onClose }) => {
  const [service, setService] = useState<ServiceInfo | null>(null);
  const [callbackUrl, setCallbackUrl] = useState('');
  const [values, setValues] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const refresh = useCallback(async () => {
    try {
      const res = await fetch('/api/connections');
      const body = await res.json();
      if (!res.ok) throw new Error(body.error);
      setCallbackUrl(body.callbackUrl);
      setService(body.services.find((s: ServiceInfo) => s.id === serviceId) ?? null);
    } catch (e: any) { setError(e.message ?? String(e)); }
  }, [serviceId]);

  useEffect(() => {
    refresh();
    const t = setInterval(refresh, 1500);
    return () => clearInterval(t);
  }, [refresh]);

  useEffect(() => {
    const close = (e: KeyboardEvent) => { if (e.key === 'Escape') onClose(); };
    window.addEventListener('keydown', close);
    return () => window.removeEventListener('keydown', close);
  }, [onClose]);

  const send = async (method: 'POST' | 'DELETE') => {
    setBusy(true); setError(null);
    try {
      const res = await fetch(`/api/connections/${serviceId}`, method === 'POST'
        ? { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(values) } : { method });
      if (!res.ok) throw new Error((await res.json()).error ?? 'Não consegui conectar.');
      setValues({});
      await refresh();
    } catch (e: any) { setError(e.message ?? String(e)); }
    finally { setBusy(false); }
  };

  const connected = service?.state === 'conectado';
  const waiting = service?.state === 'conectando' || service?.state === 'aguardando login';
  const failed = service?.state === 'erro' || service?.state === 'precisa de login';
  const complete = !!service && (service.hasSecrets || service.fields.every(f => (values[f.id] ?? '').trim().length > 0));

  return (
    <section className="hud-panel hud-setup-card" role="dialog" aria-labelledby="connect-title">
      <button type="button" className="hud-card-close" onClick={onClose} aria-label="Fechar"><X size={16} aria-hidden /></button>
      <h2 id="connect-title"><Plug size={18} aria-hidden /> {service ? `Conectar ${service.name}` : 'Conectar serviço'}</h2>
      {!service && !error && <p role="status">Carregando...</p>}
      {service && <>
        <p>{service.does}</p>
        {connected ? <p role="status">Conectado: {service.detail}.</p> : (
          <form onSubmit={e => { e.preventDefault(); send('POST'); }}>
            <ol className="hud-connect-steps">{service.steps.map(s => <li key={s}>{s}</li>)}</ol>
            {service.keyUrl && <a href={service.keyUrl} target="_blank" rel="noopener noreferrer">Abrir a página de cadastro</a>}
            {service.fields.some(f => f.id === 'clientId') && <>
              <label htmlFor="callback-url">Endereço de retorno (copie)</label>
              <input id="callback-url" type="text" readOnly value={callbackUrl} onFocus={e => e.target.select()} />
            </>}
            {service.fields.map(f => <React.Fragment key={f.id}>
              <label htmlFor={`field-${f.id}`}>{f.label}{service.hasSecrets && ' (já salvo; preencha só para trocar)'}</label>
              <input id={`field-${f.id}`} type="password" autoComplete="off" value={values[f.id] ?? ''} disabled={busy}
                onChange={e => setValues(v => ({ ...v, [f.id]: e.target.value }))} />
            </React.Fragment>)}
            {service.loginUrl
              ? <a className="hud-connect-login" href={service.loginUrl} target="_blank" rel="noopener noreferrer">Entrar no {service.name}</a>
              : <button type="submit" disabled={busy || waiting || !complete}>{busy || waiting ? 'Conectando...' : 'Conectar'}</button>}
          </form>
        )}
        {failed && <p role="alert" className="hud-setup-error">{service.detail}</p>}
        {service.state !== 'desconectado' && <button type="button" onClick={() => send('DELETE')} disabled={busy}>{waiting ? 'Cancelar' : 'Desconectar e apagar o acesso'}</button>}
      </>}
      {error && <p role="alert" className="hud-setup-error">{error}</p>}
    </section>
  );
};
