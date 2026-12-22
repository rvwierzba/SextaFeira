import React, { useState } from 'react';
import { Brain } from 'lucide-react';

const PROVIDERS = {
  groq: { name: 'Groq', field: 'groq', url: 'https://console.groq.com/keys', note: 'A mais rápida. Cerca de 100 pedidos por dia no plano grátis.' },
  gemini: { name: 'Gemini', field: 'gemini', url: 'https://aistudio.google.com/apikey', note: 'No plano grátis, o Google pode usar as conversas para melhorar os produtos dele.' },
} as const;
type ProviderId = keyof typeof PROVIDERS;

/** Aparece quando nenhum modelo de linguagem está disponível: explica o motivo e resolve em um passo. */
export const BrainSetupCard: React.FC<{ canConfigure: boolean; onReady: () => void }> = ({ canConfigure, onReady }) => {
  const [provider, setProvider] = useState<ProviderId>('groq');
  const [key, setKey] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const p = PROVIDERS[provider];

  const connect = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true); setError(null);
    try {
      const settings = await fetch('/api/settings').then(r => r.json());
      settings[p.field].apiKey = key.trim();
      const saved = await fetch('/api/settings', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(settings) });
      if (!saved.ok) throw new Error((await saved.json()).error ?? 'Não consegui salvar.');
      const test = await fetch(`/api/engines/${provider}/test`, { method: 'POST' }).then(r => r.json());
      if (!test.ok) throw new Error(`A chave foi salva, mas o teste falhou: ${test.detail}`);
      onReady();
    } catch (err: any) { setError(err.message ?? String(err)); }
    finally { setBusy(false); }
  };

  return (
    <section className="hud-panel hud-setup-card" aria-labelledby="setup-title">
      <h2 id="setup-title"><Brain size={18} aria-hidden /> Falta conectar um cérebro</h2>
      <p>Eu já escuto e falo, mas ainda não tenho um modelo de linguagem para pensar. Cole uma chave gratuita:</p>
      {!canConfigure ? <p role="note">Faça isso no computador principal, em <code>http://localhost:5000</code>.</p> : (
        <form onSubmit={connect}>
          <div role="radiogroup" aria-label="Serviço" className="hud-setup-options">
            {(Object.keys(PROVIDERS) as ProviderId[]).map(id => (
              <label key={id}><input type="radio" name="provider" checked={provider === id} onChange={() => setProvider(id)} /> {PROVIDERS[id].name}</label>
            ))}
          </div>
          <p className="hud-setup-note">{p.note} <a href={p.url} target="_blank" rel="noopener noreferrer">Criar chave grátis da {p.name}</a></p>
          <label htmlFor="brain-key">Chave da {p.name}</label>
          <input id="brain-key" type="password" autoComplete="off" value={key} onChange={e => setKey(e.target.value)} disabled={busy} />
          {error && <p role="alert" className="hud-setup-error">{error}</p>}
          <button type="submit" disabled={busy || key.trim().length < 10}>{busy ? 'Testando...' : 'Conectar e testar'}</button>
        </form>
      )}
      <p className="hud-setup-note">Prefere tudo local? Instale o <a href="https://ollama.com" target="_blank" rel="noopener noreferrer">Ollama</a> e rode <code>ollama pull gemma4:e2b-it-qat</code>. Depois, escolha esse modelo em Configurações.</p>
    </section>
  );
};
