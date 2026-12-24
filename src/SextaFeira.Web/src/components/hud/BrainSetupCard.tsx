import React, { lazy, Suspense, useState } from 'react';
import { Brain, X } from 'lucide-react';
import { isApp } from '../../lib/core';
import { receive } from '../../lib/phoneKey';

const KeyScanner = lazy(() => import('./KeyScanner'));

/** Liga o Gemma, do Google: grátis e bem mais capaz que o modelo que cabe no aparelho. A mesma tela na web e no aplicativo. */
export const BrainSetupCard: React.FC<{ ready: boolean; canConfigure: boolean; onReady: (message: string) => void; onClose: () => void }> = ({ ready, canConfigure, onReady, onClose }) => {
  const [key, setKey] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [scanning, setScanning] = useState(false);

  const connect = async (typed: string) => {
    setBusy(true); setError(null);
    try {
      const r = await fetch('/api/brain/gemma', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ key: typed.trim() }) });
      const body = await r.json();
      if (!r.ok) throw new Error(body.error ?? 'Não consegui conectar.');
      setKey('');
      onReady(body.message);
    } catch (err: any) { setError(err.message ?? String(err)); }
    finally { setBusy(false); }
  };

  const bring = async (pass: string) => {
    setBusy(true); setError(null);
    try { onReady(await receive(pass)); } catch (err: any) { setError(err.message ?? String(err)); } finally { setBusy(false); }
  };

  return (
    <section className="hud-panel hud-setup-card" aria-labelledby="setup-title">
      <button type="button" className="hud-card-close" onClick={onClose} aria-label="Fechar"><X size={16} /></button>
      <h2 id="setup-title"><Brain size={18} aria-hidden /> {ready ? 'Quer que eu pense melhor?' : 'Falta conectar um cérebro'}</h2>
      <p>O Google hospeda de graça o Gemma 4, um modelo muito maior do que {isApp ? 'este celular' : 'este computador'} aguenta. {ready ? 'O modelo daqui fica de reserva, para quando faltar internet ou acabar a cota do dia.' : ''}</p>
      {scanning ? (
        <Suspense fallback={<p>Abrindo a câmera...</p>}>
          <KeyScanner onKey={k => { setScanning(false); void bring(k); }} onCancel={() => setScanning(false)} />
        </Suspense>
      ) : !canConfigure ? <p role="note">Faça isso no computador principal, em <code>http://localhost:5000</code>.</p> : (
        <form onSubmit={e => { e.preventDefault(); void connect(key); }}>
          {isApp && (
            <>
              <p>Já configurou no computador? Aponte a câmera e trago a chave e os serviços.</p>
              <button type="button" disabled={busy} onClick={() => { setError(null); setScanning(true); }}>{busy ? 'Testando...' : 'Ler o código do computador'}</button>
              <p>Se não, crie uma:</p>
            </>
          )}
          <ol className="hud-connect-steps">
            <li>Abra o <a href="https://aistudio.google.com/apikey" target="_blank" rel="noopener noreferrer">Google AI Studio</a> e crie uma chave em um <strong>projeto novo, sem faturamento</strong>.</li>
            <li>Cole a chave aqui.</li>
          </ol>
          <label htmlFor="brain-key">Chave do Google</label>
          <input id="brain-key" type="password" autoComplete="off" autoCapitalize="off" spellCheck={false} value={key} onChange={e => setKey(e.target.value)} disabled={busy} />
          {error && <p role="alert" className="hud-setup-error">{error}</p>}
          <button type="submit" disabled={busy || key.trim().length < 20}>{busy ? 'Testando...' : 'Conectar'}</button>
        </form>
      )}
      <p className="hud-setup-note">No plano grátis, o Google pode guardar o texto das conversas para melhorar os produtos dele, e pessoas podem ler. Não conte segredos. O som da sua voz não vai, e o que vier do Gmail e dos outros serviços também não.</p>
    </section>
  );
};
