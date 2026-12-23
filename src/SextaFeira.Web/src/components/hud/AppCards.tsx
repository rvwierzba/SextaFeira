import React, { useEffect, useState } from 'react';
import { X } from 'lucide-react';

/** Como está o modelo neste celular. */
export interface AppModel { phase: 'missing' | 'downloading' | 'checking' | 'loading' | 'reading' | 'ready' | 'error'; done: number; total: number; speed: number; message?: string | null; }
/** Versão nova do aplicativo. */
export interface AppUpdate { phase: 'none' | 'available' | 'downloading' | 'ready' | 'installing' | 'error'; version: string; size: number; done: number; notes?: string | null; message?: string | null; }

type Call = (method: string, ...args: unknown[]) => Promise<any>;
const gb = (bytes: number) => `${(bytes / 1e9).toLocaleString('pt-BR', { maximumFractionDigits: 2 })} GB`;
const mb = (bytes: number) => `${Math.round(bytes / 1e6)} MB`;

/** Baixar e carregar o modelo na primeira vez. */
export const AppModelCard: React.FC<{ model: AppModel; call: Call }> = ({ model, call }) => {
  if (model.phase === 'ready' || model.phase === 'reading') return null;
  const left = model.total - model.done;
  return (
    <section className="hud-panel hud-setup-card" aria-labelledby="model-title">
      <h2 id="model-title">{model.phase === 'loading' ? 'Carregando o modelo' : model.phase === 'error' ? 'O modelo não carregou' : model.phase === 'missing' ? 'Falta baixar o modelo' : 'Baixando o modelo'}</h2>
      {model.phase === 'missing' && <p>Para pensar sozinha neste celular, preciso baixar o modelo de linguagem uma vez: {gb(left)}. Prefira o Wi-Fi.</p>}
      {model.phase === 'downloading' && <p>{gb(model.done)} de {gb(model.total)}{model.speed > 0 && `, ${(model.speed / 1e6).toLocaleString('pt-BR', { maximumFractionDigits: 1 })} MB/s`}. Deixe o aplicativo aberto.</p>}
      {model.phase === 'checking' && <p>Conferindo o arquivo...</p>}
      {model.phase === 'loading' && <p>Leva alguns segundos.</p>}
      {model.message && <p role="alert" className="hud-setup-error">{model.message}</p>}
      {(model.phase === 'downloading' || model.phase === 'checking') && <progress className="hud-progress" max={model.total} value={model.done} aria-label="Download do modelo" />}
      {model.phase === 'missing' && <button type="button" onClick={() => void call('DownloadModel')}>{model.done > 0 ? 'Continuar o download' : 'Baixar o modelo'}</button>}
      {model.phase === 'error' && (
        <div className="hud-approval-actions">
          <button type="button" className="hud-approval-no" onClick={() => void call('CopyReport')}>Copiar medidas</button>
          <button type="button" onClick={() => void call('LoadModel')}>Tentar de novo</button>
        </div>
      )}
    </section>
  );
};

/** Versão nova: uma faixa no alto, sem parar a conversa. */
export const AppUpdateBar: React.FC<{ update: AppUpdate; call: Call; onClose: () => void }> = ({ update, call, onClose }) => {
  if (update.phase === 'none') return null;
  const text = {
    available: `Versão ${update.version} disponível (${mb(update.size)}).`,
    downloading: `Baixando a versão ${update.version}: ${mb(update.done)} de ${mb(update.size)}.`,
    ready: `Versão ${update.version} pronta. O aplicativo fecha para instalar; depois é só abrir de novo.`,
    installing: 'Instalando...',
    error: update.message ?? 'Não consegui atualizar.',
  }[update.phase];
  return (
    <section className="hud-panel hud-update-bar" role="status">
      <span>{text}</span>
      {update.phase === 'available' && <button type="button" onClick={() => void call('DownloadUpdate')}>Baixar</button>}
      {update.phase === 'ready' && <button type="button" onClick={() => void call('InstallUpdate')}>Atualizar</button>}
      {update.phase === 'error' && <button type="button" onClick={() => void call('CheckUpdate')}>Tentar de novo</button>}
      {update.phase !== 'installing' && <button type="button" className="hud-update-close" onClick={onClose} aria-label="Fechar aviso"><X size={14} /></button>}
    </section>
  );
};

interface AppInfo { version: string; model: string; userName: string; }

/** Configurações do aplicativo: só o que existe no celular. */
export const AppSettings: React.FC<{ call: Call; onClose: () => void }> = ({ call, onClose }) => {
  const [info, setInfo] = useState<AppInfo | null>(null);
  const [name, setName] = useState('');
  const [note, setNote] = useState<string | null>(null);
  useEffect(() => { call('AppInfo').then((i: AppInfo) => { setInfo(i); setName(i.userName); }).catch(e => setNote(String(e.message ?? e))); }, [call]);
  const run = async (work: Promise<string>) => { setNote('Só um instante...'); try { setNote(await work); } catch (e: any) { setNote(e.message ?? String(e)); } };
  return (
    <section className="hud-panel hud-setup-card" aria-labelledby="app-settings-title">
      <button type="button" className="hud-card-close" onClick={onClose} aria-label="Fechar"><X size={16} /></button>
      <h2 id="app-settings-title">Configurações</h2>
      {info && (
        <>
          <form onSubmit={e => { e.preventDefault(); void run(call('SaveName', name)); }}>
            <label htmlFor="app-name">Como ela chama você</label>
            <input id="app-name" type="text" value={name} maxLength={40} onChange={e => setName(e.target.value)} />
            <button type="submit">Salvar</button>
          </form>
          <p className="hud-setup-note">Versão {info.version}. Modelo {info.model}, rodando neste celular. Voz, aprendizado e serviços ainda não chegaram ao aplicativo.</p>
          <div className="hud-approval-actions">
            <button type="button" className="hud-approval-no" onClick={() => void run(call('CopyReport'))}>Copiar medidas</button>
            <button type="button" className="hud-approval-no" onClick={() => void run(call('CheckUpdate'))}>Buscar atualização</button>
          </div>
          <p className="hud-setup-note">
            Modelo <a href="https://huggingface.co/fabriciocarraro/LFM3-1.7B-BR" target="_blank" rel="noopener noreferrer">LFM3 1.7B BR</a> (licença LFM Open 1.0). Motor <a href="https://github.com/ggml-org/llama.cpp" target="_blank" rel="noopener noreferrer">llama.cpp</a> (licença MIT).
          </p>
        </>
      )}
      {note && <p role="status" className="hud-setup-note">{note}</p>}
    </section>
  );
};
