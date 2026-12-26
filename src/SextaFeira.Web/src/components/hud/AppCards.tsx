import React, { useEffect, useState } from 'react';
import { X } from 'lucide-react';
import type { Speaker } from '../../lib/speaker';
import { frameReport } from '../../lib/frames';

/** Algo que o celular baixa uma vez e carrega: o modelo, a voz ou o ouvido grande. */
export interface AppDownload { phase: 'none' | 'missing' | 'downloading' | 'checking' | 'loading' | 'reading' | 'ready' | 'error'; done: number; total: number; speed: number; message?: string | null; }
/** Versão nova do aplicativo. */
export interface AppUpdate { phase: 'none' | 'available' | 'downloading' | 'ready' | 'installing' | 'error'; version: string; size: number; done: number; notes?: string | null; message?: string | null; }

type Call = (method: string, ...args: unknown[]) => Promise<any>;
const gb = (bytes: number) => `${(bytes / 1e9).toLocaleString('pt-BR', { maximumFractionDigits: 2 })} GB`;
const mb = (bytes: number) => `${Math.round(bytes / 1e6)} MB`;

/** Baixar e carregar o modelo na primeira vez. */
export const AppModelCard: React.FC<{ model: AppDownload; call: Call; onBrain: () => void }> = ({ model, call, onBrain }) => {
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
      {model.phase === 'missing' && (
        <div className="hud-approval-actions">
          <button type="button" className="hud-approval-no" onClick={onBrain}>Usar o Gemma</button>
          <button type="button" onClick={() => void call('DownloadModel')}>{model.done > 0 ? 'Continuar' : 'Baixar o modelo'}</button>
        </div>
      )}
      {model.phase === 'error' && (
        <div className="hud-approval-actions">
          <button type="button" className="hud-approval-no" onClick={() => void call('CopyReport')}>Copiar medidas</button>
          <button type="button" onClick={() => void call('LoadModel')}>Tentar de novo</button>
        </div>
      )}
    </section>
  );
};

/** Voz e ouvido. Dá para deixar para depois e conversar por texto. */
export const AppVoiceCard: React.FC<{ voice: AppDownload; call: Call; onClose: () => void }> = ({ voice, call, onClose }) => {
  if (voice.phase === 'ready' || voice.phase === 'loading') return null;
  return (
    <section className="hud-panel hud-setup-card" aria-labelledby="voice-title">
      <h2 id="voice-title">{voice.phase === 'error' ? 'A voz não carregou' : voice.phase === 'missing' ? 'Quer conversar por voz?' : 'Baixando a voz'}</h2>
      {voice.phase === 'missing' && <p>Para ouvir e falar sem internet, preciso baixar a voz e o ouvido uma vez: {mb(voice.total - voice.done)}. Prefira o Wi-Fi.</p>}
      {voice.phase === 'downloading' && <p>{mb(voice.done)} de {mb(voice.total)}{voice.speed > 0 && `, ${(voice.speed / 1e6).toLocaleString('pt-BR', { maximumFractionDigits: 1 })} MB/s`}. Pode conversar por texto enquanto isso.</p>}
      {voice.message && <p role="alert" className="hud-setup-error">{voice.message}</p>}
      {voice.phase === 'downloading' && <progress className="hud-progress" max={voice.total} value={voice.done} aria-label="Download da voz" />}
      <div className="hud-approval-actions">
        <button type="button" className="hud-approval-no" onClick={onClose}>{voice.phase === 'downloading' ? 'Esconder' : 'Agora não'}</button>
        {voice.phase === 'missing' && <button type="button" onClick={() => void call('DownloadVoice')}>{voice.done > 0 ? 'Continuar' : 'Baixar'}</button>}
        {voice.phase === 'error' && <button type="button" onClick={() => void call('LoadVoice')}>Tentar de novo</button>}
      </div>
    </section>
  );
};

/** O ouvido e o aprendizado da versão web. Opcional: sem eles, ela conversa com o ouvido leve. */
export const AppExtraCard: React.FC<{ extra: AppDownload; call: Call; onClose: () => void }> = ({ extra, call, onClose }) => {
  if (extra.phase !== 'missing' && extra.phase !== 'downloading') return null;
  return (
    <section className="hud-panel hud-setup-card" aria-labelledby="extra-title">
      <h2 id="extra-title">{extra.phase === 'missing' ? 'Quer que eu entenda melhor?' : 'Baixando o ouvido e o aprendizado'}</h2>
      {extra.phase === 'missing' && <p>Posso usar aqui o mesmo ouvido e o mesmo aprendizado da versão do computador. É um download só, de {mb(extra.total - extra.done)}. Prefira o Wi-Fi.</p>}
      {extra.phase === 'downloading' && <p>{mb(extra.done)} de {mb(extra.total)}{extra.speed > 0 && `, ${(extra.speed / 1e6).toLocaleString('pt-BR', { maximumFractionDigits: 1 })} MB/s`}. Pode conversar normalmente enquanto isso.</p>}
      {extra.message && <p role="alert" className="hud-setup-error">{extra.message}</p>}
      {extra.phase === 'downloading' && <progress className="hud-progress" max={extra.total} value={extra.done} aria-label="Download do ouvido e do aprendizado" />}
      <div className="hud-approval-actions">
        <button type="button" className="hud-approval-no" onClick={onClose}>{extra.phase === 'downloading' ? 'Esconder' : 'Agora não'}</button>
        {extra.phase === 'missing' && <button type="button" onClick={() => void call('DownloadExtra')}>{extra.done > 0 ? 'Continuar' : 'Baixar'}</button>}
      </div>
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

interface AppInfo { version: string; model: string; cloud: boolean; backup: boolean; backupSize: number; userName: string; googleEar: boolean; ear: string; otherLanguages: boolean; languagesMissing: number; hearsLanguages: boolean; googleVoice: boolean; }

/** Configurações do aplicativo: só o que existe no celular. */
export const AppSettings: React.FC<{ call: Call; speaker: Speaker; onClose: () => void; onBrain: () => void; onServices: () => void }> = ({ call, speaker, onClose, onBrain, onServices }) => {
  const [info, setInfo] = useState<AppInfo | null>(null);
  const [name, setName] = useState('');
  const [note, setNote] = useState<string | null>(null);
  useEffect(() => { call('AppInfo').then((i: AppInfo) => { setInfo(i); setName(i.userName); }).catch(e => setNote(String(e.message ?? e))); }, [call]);
  const run = async (work: Promise<string>) => { setNote('Só um instante...'); try { setNote(await work); } catch (e: any) { setNote(e.message ?? String(e)); } };
  const change = (method: string, value: boolean) => run(call(method, value).then(async (said: string) => { setInfo(await call('AppInfo')); return said; }));
  const hear = (google: boolean) => run(call('VoiceSample', google).then(({ pieces, message }: { pieces: string[]; message: string }) => {
    speaker.stop();
    pieces.forEach((p, i) => speaker.enqueue('teste-voz', i, p));
    speaker.finishTurn('teste-voz', pieces.length);
    return message;
  }));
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
          <p className="hud-setup-note">Versão {info.version}. Modelo {info.model}, {info.cloud ? 'pela internet' : 'rodando neste celular'}. O microfone só funciona com o aplicativo aberto. Lembretes ainda não chegaram aqui.</p>
          <button type="button" className="hud-wide-btn" onClick={onServices}>Serviços: Google, Spotify, GitHub</button>
          <button type="button" className="hud-wide-btn" onClick={onBrain}>{info.cloud ? 'Trocar a chave do Google' : 'Conectar o Gemma'}</button>
          {info.cloud && !info.backup && (
            <>
              <p className="hud-setup-note">Sem o modelo de reserva, eu paro quando faltar internet ou a cota do Gemma acabar.</p>
              <button type="button" className="hud-wide-btn" onClick={() => { onClose(); void call('DownloadModel'); }}>Baixar a reserva ({gb(info.backupSize)})</button>
            </>
          )}
          <p className="hud-setup-note">Minha voz agora é a {info.googleVoice ? 'do Google, que vem no Android' : 'Erinome'}. Ouça as duas antes de escolher.</p>
          <div className="hud-approval-actions">
            <button type="button" className="hud-approval-no" onClick={() => void hear(false)}>Ouvir a Erinome</button>
            <button type="button" className="hud-approval-no" onClick={() => void hear(true)}>Ouvir a do Google</button>
          </div>
          <button type="button" className="hud-wide-btn" style={{ marginTop: 10 }} onClick={() => void change('SetGoogleVoice', !info.googleVoice)}>{info.googleVoice ? 'Voltar para a Erinome' : 'Usar a voz do Google'}</button>
          <p className="hud-setup-note">{info.googleEar ? `Ouço com ${info.ear}. O reconhecimento do Google é o que mais acerta, e o som da sua fala vai para ele.` : `Ouço com ${info.ear}, e o som da sua fala não sai do celular.`}</p>
          <button type="button" className="hud-wide-btn" onClick={() => void change('SetGoogleEar', !info.googleEar)}>{info.googleEar ? 'Ouvir só no celular' : 'Ouvir com o Google'}</button>
          <p className="hud-setup-note">{info.otherLanguages
            ? info.hearsLanguages
              ? 'Ouço e falo português, inglês, espanhol, francês, italiano e alemão. Em português, entendo um pouco menos os nomes.'
              : 'Respondo em outras línguas se você escrever. O ouvido delas não está carregado: por voz, só português.'
            : `Posso conversar também em inglês, espanhol, francês, italiano e alemão. Em português, passo a entender um pouco menos os nomes.${info.languagesMissing > 0 ? ` Download de ${mb(info.languagesMissing)}.` : ''}`}</p>
          <button type="button" className="hud-wide-btn" onClick={() => void change('SetLanguages', !info.otherLanguages)}>{info.otherLanguages ? 'Voltar a ouvir só português' : 'Conversar em outras línguas'}</button>
          <div className="hud-approval-actions">
            <button type="button" className="hud-approval-no" onClick={() => void run(call('CopyReport', frameReport()))}>Copiar medidas</button>
            <button type="button" className="hud-approval-no" onClick={() => void run(call('CheckUpdate'))}>Buscar atualização</button>
          </div>
          <p className="hud-setup-note">
            Modelo <a href="https://huggingface.co/fabriciocarraro/LFM3-1.7B-BR" target="_blank" rel="noopener noreferrer">LFM3 1.7B BR</a> (licença LFM Open 1.0). Motor <a href="https://github.com/ggml-org/llama.cpp" target="_blank" rel="noopener noreferrer">llama.cpp</a> (licença MIT). Ouvido <a href="https://huggingface.co/alefiury/parakeet-tdt-0.6b-v3-ptBR-TAGARELA-onnx" target="_blank" rel="noopener noreferrer">Parakeet TAGARELA</a>. Ouvido leve <a href="https://huggingface.co/nvidia/stt_pt_fastconformer_hybrid_large_pc" target="_blank" rel="noopener noreferrer">FastConformer</a>, da NVIDIA (CC BY-NC 4.0, uso não comercial). Aprendizado <a href="https://ai.google.dev/gemma/docs/embeddinggemma" target="_blank" rel="noopener noreferrer">EmbeddingGemma</a>, do Google (<a href="https://ai.google.dev/gemma/terms" target="_blank" rel="noopener noreferrer">termos da Gemma</a>). Voz <a href="https://huggingface.co/marcosremar2/pocket-tts-erinome-pt" target="_blank" rel="noopener noreferrer">Erinome</a>. Outras línguas: <a href="https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx" target="_blank" rel="noopener noreferrer">Parakeet v3</a>, da NVIDIA (CC BY 4.0), e <a href="https://huggingface.co/Supertone/supertonic-3" target="_blank" rel="noopener noreferrer">Supertonic 3</a>.
          </p>
        </>
      )}
      {note && <p role="status" className="hud-setup-note">{note}</p>}
    </section>
  );
};
