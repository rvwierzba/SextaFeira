import React, { useCallback, useEffect, useState } from 'react';
import { Brain } from 'lucide-react';

interface BrainInfo { engine: string; displayName: string; model: string; models: string[]; unavailable: Record<string, string>; canConfigure: boolean; }

/** Modelo em uso e troca rápida, sem abrir as configurações. `version` muda quando alguém troca por voz ou em outro aparelho. */
export const ModelPicker: React.FC<{ version: number; online: boolean }> = ({ version, online }) => {
  const [brain, setBrain] = useState<BrainInfo | null>(null);
  const [switching, setSwitching] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const refresh = useCallback(async () => {
    try {
      const r = await fetch('/api/brain');
      if (r.ok) setBrain(await r.json());
    } catch { /* sem conexão: o indicador de conexão já mostra */ }
  }, []);

  useEffect(() => { if (online) void refresh(); }, [online, version, refresh]);
  useEffect(() => {
    if (!error) return;
    const t = window.setTimeout(() => setError(null), 9000);
    return () => clearTimeout(t);
  }, [error]);

  const change = async (model: string) => {
    setSwitching(model); setError(null);
    try {
      const r = await fetch('/api/brain', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ model }) });
      const body = await r.json();
      if (!r.ok) setError(body.error ?? 'Não consegui trocar.');
      await refresh();
    } catch { setError('Sem conexão com o núcleo.'); }
    finally { setSwitching(null); }
  };

  if (!brain) return null;
  const models = brain.models.includes(brain.model) ? brain.models : [brain.model, ...brain.models];
  const blocked = models.filter(m => brain.unavailable[m]);
  return (
    <div className="hud-model-picker">
      <label className="hud-dock-toggle-btn" title={`Modelo em uso (${brain.displayName})`}>
        <Brain size={13} aria-hidden />
        <select aria-label="Modelo de IA" value={switching ?? brain.model} disabled={!brain.canConfigure || switching !== null}
          onChange={e => void change(e.target.value)}>
          {models.filter(m => !brain.unavailable[m]).map(m => <option key={m} value={m}>{m}</option>)}
          {/* Continuam clicáveis: escolher um deles testa de novo, e a cota pode ter voltado. */}
          {blocked.length > 0 && <optgroup label="Sem uso agora">
            {blocked.map(m => <option key={m} value={m}>{m} ({brain.unavailable[m]})</option>)}
          </optgroup>}
        </select>
      </label>
      {(switching || error) && <div role="status" className="hud-model-note">{switching ? `Testando o ${switching}...` : error}</div>}
    </div>
  );
};
