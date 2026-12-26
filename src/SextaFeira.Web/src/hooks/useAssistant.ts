import { useCallback, useEffect, useRef, useState } from 'react';
import { AgentVisualState } from '../components/3d/HologramCoreCanvas';
import { pcmToBase64 } from '../lib/micCapture';
import { VoiceCapture } from '../lib/voiceCapture';
import { Speaker } from '../lib/speaker';
import { chooseGoogleVoice, hasGoogleVoice, wantsGoogleVoice } from '../lib/googleVoice';
import { getDevice } from '../lib/device';
import { CONNECTED, connectCore, isApp, type Hub } from '../lib/core';
import type { AppDownload, AppUpdate } from '../components/hud/AppCards';
import { takeCompanionKey } from '../lib/companionKey';
import type { ApprovalInfo } from '../components/hud/ApprovalCard';
import type { ProgrammerView } from '../components/hud/ProgrammerCard';
import type { PageView } from '../components/hud/PageWindow';

export interface LogEntry {
  id: string;
  kind: 'user' | 'assistant' | 'tool' | 'ignored' | 'notice';
  text: string;
  detail?: string;
  deviceName?: string;
  ok?: boolean;
  url?: string;
}

export interface PageInfo { url: string; title: string; opened: boolean; }

export interface DeviceSummary { deviceId: string; name: string; kind: string; micActive: boolean; }

export interface ConversationInfo { id: string; title: string; }

type ConnState = 'connecting' | 'online' | 'offline';

const LATER = 'sexta-gemma-depois';

const uid = () => Math.random().toString(36).slice(2, 10);

/** Só roda com a permissão já dada, ou no clique que a pede. */
const sendPosition = (hub: Hub) => new Promise<number>((resolve, reject) => navigator.geolocation.getCurrentPosition(
  p => hub.send('Position', p.coords.latitude, p.coords.longitude, p.coords.accuracy).then(() => resolve(p.coords.accuracy), reject),
  e => { hub.send('Position', null, null, null).catch(() => {}); reject(e); },
  { enableHighAccuracy: true, timeout: 6000, maximumAge: 120000 }));

export function useAssistant() {
  const device = useRef(getDevice()).current;
  const [connection, setConnection] = useState<ConnState>('connecting');
  const [agentState, setAgentState] = useState<AgentVisualState>('IDLE');
  const [statusText, setStatusText] = useState('Conectando ao núcleo...');
  const [micOn, setMicOn] = useState(false);
  const [micError, setMicError] = useState<string | null>(null);
  const [lastUser, setLastUser] = useState('');
  const [partial, setPartial] = useState(''); // o que está sendo dito agora
  const [assistantText, setAssistantText] = useState('');
  const [log, setLog] = useState<LogEntry[]>([]);
  const [devices, setDevices] = useState<DeviceSummary[]>([]);
  const [lastLatency, setLastLatency] = useState<{ engine: string; model: string; ttftMs: number; totalMs: number } | null>(null);

  const [conversation, setConversation] = useState<ConversationInfo | null>(null);
  const [approval, setApproval] = useState<ApprovalInfo | null>(null); // ação esperando o "sim"
  const [page, setPage] = useState<PageInfo | null>(null); // o navegador não deixou abrir sozinho: vira botão
  const [pageView, setPageView] = useState<PageView | null>(null); // a janela de navegador dentro dela
  const [askPlace, setAskPlace] = useState(false); // ela precisa saber onde a pessoa está, e o navegador ainda não perguntou
  const refusedPlace = useRef(false);
  const [connecting, setConnecting] = useState<string | null>(null);   // serviço com o formulário aberto
  const [programmer, setProgrammer] = useState<ProgrammerView | null>(null);
  const [programmerOpen, setProgrammerOpen] = useState(false);
  const seenCode = useRef<string | null>(null); // o que o cartão já mostrou, para abrir só com novidade
  const [settingsVersion, setSettingsVersion] = useState(0);
  const [appModel, setAppModel] = useState<AppDownload | null>(null);    // só no aplicativo
  const [appVoice, setAppVoice] = useState<AppDownload | null>(null);
  const [appExtra, setAppExtra] = useState<AppDownload | null>(null); // o ouvido grande e o aprendizado da web
  const [askExtra, setAskExtra] = useState(isApp);
  const [askVoice, setAskVoice] = useState(isApp); // mostrar o pedido de baixar a voz
  const voiceRef = useRef<AppDownload | null>(null);
  const earRef = useRef({ ready: false, live: false }); // só no aplicativo: o microfone não espera a voz dela
  const [appUpdate, setAppUpdate] = useState<AppUpdate | null>(null);
  const [brain, setBrain] = useState<{ ready: boolean; cloud: boolean; canConfigure: boolean; canShareKey: boolean } | null>(null);
  const [askBrain, setAskBrain] = useState(() => localStorage.getItem(LATER) === null); // oferecer o Gemma até a pessoa fechar

  const hubRef = useRef<Hub | null>(null);
  const micRef = useRef<VoiceCapture | null>(null);
  const speakerRef = useRef<Speaker | null>(null);
  const busyRef = useRef(false); // há um turno em andamento
  const currentTurnRef = useRef<string | null>(null);
  const micLevelRef = useRef(0);
  const speakLevelRef = useRef(0);
  const level = useRef({ get current() { return Math.max(micLevelRef.current, speakLevelRef.current); } }).current; // microfone ou fala, para a esfera

  const pushLog = useCallback((e: Omit<LogEntry, 'id'>) => {
    setLog(prev => [...prev.slice(-80), { ...e, id: uid() }]);
  }, []);

  // ── Fala ────────────────────────────────────────────────────────────────
  if (!speakerRef.current) {
    speakerRef.current = new Speaker({
      onSpeakingChange: speaking => {
        if (speaking) setAgentState('SPEAKING');
        else if (!busyRef.current) setAgentState(micRef.current?.active ? 'LISTENING' : 'IDLE');
      },
      onLevel: l => { speakLevelRef.current = l; },
      onTurnPlaybackFinished: () => {
        hubRef.current?.invoke('PlaybackFinished').catch(() => {});
        if (!busyRef.current) {
          setAgentState(micRef.current?.active ? 'LISTENING' : 'IDLE');
          setStatusText(micRef.current?.active ? 'Pode continuar falando...' : 'Pronta.');
        }
      },
    });
  }

  const refreshBrain = useCallback(async () => {
    try {
      const s = await fetch('/api/status').then(r => r.json());
      setBrain({ ready: s.brainReady, cloud: s.cloudBrain, canConfigure: s.canConfigure, canShareKey: s.canShareKey ?? false });
    } catch { /* sem conexão: o indicador de conexão já mostra */ }
  }, []);

  useEffect(() => {
    if (connection === 'online') refreshBrain();
  }, [connection, refreshBrain, settingsVersion, appModel?.phase]);

  // ── Conexão ─────────────────────────────────────────────────────────────
  useEffect(() => {
    const hub = connectCore();
    hubRef.current = hub;

    const register = () => hub.invoke('Register', device.id, device.name, device.kind)
      .then(() => hub.invoke('SetMicState', micRef.current?.active ?? false))
      .then(() => { const key = takeCompanionKey(); return key ? hub.invoke('PairCompanion', key) : undefined; })
      .then(async () => { if (!isApp && wantsGoogleVoice() && await hasGoogleVoice()) await hub.invoke('UseOwnVoice', true); });

    hub.on('state', (s: { state: string; detail: string; deviceId: string }) => {
      if (s.state === 'IDLE') { if (!speakerRef.current?.isSpeaking && !busyRef.current) setAgentState(micRef.current?.active ? 'LISTENING' : 'IDLE'); return; }
      if (s.state === 'TRANSCRIBING') { if (!busyRef.current) { setAgentState('THINKING'); setStatusText('Entendendo...'); } return; }
      busyRef.current = true;
      if (!speakerRef.current?.isSpeaking) setAgentState(s.state === 'EXECUTING' ? 'EXECUTING' : 'THINKING');
      setStatusText(s.detail);
    });

    hub.on('partial', (text: string) => { if (micRef.current?.hearing) setPartial(text); });

    hub.on('transcript', (t: { deviceId: string; deviceName: string; text: string; accepted: boolean; reason?: string; continues?: boolean }) => {
      if (t.deviceId === device.id) setPartial('');
      if (t.accepted) {
        setApproval(null); // só a resposta seguinte vale
        setPage(null);
        setLastUser(t.text);
        setAssistantText('');
        // Completou a frase depois de uma pausa: o pedido inteiro toma o lugar da primeira parte.
        if (t.continues) setLog(prev => { const i = prev.map(e => e.kind).lastIndexOf('user'); return prev.filter((_, k) => k !== i); });
        pushLog({ kind: 'user', text: t.text, deviceName: t.deviceName });
      } else if (t.text) {
        pushLog({ kind: 'ignored', text: t.text, detail: t.reason, deviceName: t.deviceName });
        if (t.deviceId === device.id && !busyRef.current && !speakerRef.current?.isSpeaking) {
          setAssistantText(''); // a resposta antiga na tela parecia ser a resposta a esta fala
          setStatusText('Ouvi, mas não achei que era comigo. Comece com "Sexta-feira".');
        }
      }
    });

    hub.on('assistantDelta', (d: { turnId: string; text: string }) => {
      if (currentTurnRef.current !== d.turnId) { currentTurnRef.current = d.turnId; setAssistantText(''); }
      setAssistantText(prev => prev + d.text);
    });

    hub.on('assistantAudio', (a: { turnId: string; seq: number; audio?: string; text?: string; language?: string; targetDeviceId: string }) => {
      // Só o dispositivo que fez a pergunta fala; os outros mostram a legenda.
      if (a.targetDeviceId === device.id) speakerRef.current?.enqueue(a.turnId, a.seq, a.audio ?? { text: a.text ?? '', language: a.language ?? 'pt' });
    });

    hub.on('tool', (t: { name: string; label?: string; phase: string; ok?: boolean; preview?: string; ms?: number; args?: string }) => {
      if (t.phase === 'end') pushLog({ kind: 'tool', text: t.label ?? t.name, detail: `${t.ms} ms · ${t.preview ?? ''}`, ok: t.ok });
    });

    hub.on('assistantDone', (d: { turnId: string; text: string; engine?: string; model?: string; ttftMs?: number; totalMs?: number; targetDeviceId: string; audioCount: number; cancelled?: boolean }) => {
      busyRef.current = false;
      if (d.text) pushLog({ kind: 'assistant', text: d.text });
      if (d.engine && d.totalMs) setLastLatency({ engine: d.engine, model: d.model ?? '', ttftMs: d.ttftMs ?? 0, totalMs: d.totalMs });
      if (d.targetDeviceId === device.id) speakerRef.current?.finishTurn(d.turnId, d.audioCount);
      if (!speakerRef.current?.isSpeaking) {
        setAgentState(micRef.current?.active ? 'LISTENING' : 'IDLE');
        setStatusText(micRef.current?.active ? 'Ouvindo...' : 'Pronta.');
      }
    });

    hub.on('locate', async (q: { deviceId: string; ask: boolean }) => {
      if (q.deviceId !== device.id) return;
      const state = !navigator.geolocation ? 'denied' : await navigator.permissions?.query({ name: 'geolocation' }).then(p => p.state, () => 'prompt') ?? 'prompt';
      if (state === 'granted') { sendPosition(hub).catch(() => {}); return; }
      hub.send('Position', null, null, null).catch(() => {});
      if (state === 'prompt' && q.ask && !refusedPlace.current) setAskPlace(true);
      else if (state === 'denied' && q.ask) setStatusText('A localização está bloqueada neste navegador. Libere no cadeado, ao lado do endereço.');
    });

    hub.on('page', (p: PageInfo) => {
      if (!p.url.startsWith('https://')) return;
      const tab = p.opened ? null : window.open(p.url, '_blank');
      if (tab) tab.opener = null;
      setPage(p.opened || tab ? null : p);
      pushLog({ kind: 'notice', text: `${p.url.startsWith('https://www.google.com/search') ? 'Google' : 'Página'}: ${p.title}`, url: p.url });
    });

    hub.on('pageView', (v: PageView) => setPageView(v));
    hub.on('settingsChanged', () => setSettingsVersion(v => v + 1));
    hub.on('approval', (a: ApprovalInfo) => setApproval(a));
    hub.on('programmer', (v: ProgrammerView) => {
      const news = v.phase ? 'trabalhando' : v.result?.jobId ?? '';
      const before = seenCode.current;
      seenCode.current = news;
      setProgrammer(v);
      // Ao abrir a página, o resultado antigo não salta na frente.
      if (v.setup || (before !== null && news !== before && news !== '')) setProgrammerOpen(true);
    });
    hub.on('connectService', (id: string) => setConnecting(id));
    hub.on('appEar', (e: { ready: boolean; live: boolean }) => {
      if (e.ready && !earRef.current.ready && !busyRef.current && !micRef.current?.active) setStatusText('Pronta. Toque no microfone para conversar.');
      earRef.current = e;
    });
    hub.on('appVoice', (v: AppDownload) => {
      voiceRef.current = v;
      setAppVoice(v);
    });
    hub.on('appExtra', (v: AppDownload) => setAppExtra(v));
    hub.on('appModel', (m: AppDownload) => {
      setAppModel(m);
      if ((m.phase === 'reading' || m.phase === 'ready') && m.message && !busyRef.current) setStatusText(m.message);
    });
    hub.on('appUpdate', (u: AppUpdate) => setAppUpdate(u));
    hub.on('stopAudio', () => speakerRef.current?.stop());
    hub.on('notice', (msg: string) => { pushLog({ kind: 'notice', text: msg }); setStatusText(msg); });
    hub.on('devices', (list: DeviceSummary[]) => setDevices(list));
    // Conversa atual: ao conectar, ao trocar ou ao começar uma nova.
    hub.on('conversation', (c: { id: string; title: string; messages: { role: 'user' | 'assistant'; text: string }[] }) => {
      setConversation({ id: c.id, title: c.title });
      setLog(c.messages.map(m => ({ id: uid(), kind: m.role, text: m.text })));
      setLastUser(''); setAssistantText(''); setApproval(null);
    });
    // A fala tinha sido aceita, mas o modelo entendeu que era conversa com outra pessoa.
    hub.on('notForMe', (t: { text: string; targetDeviceId: string }) => {
      busyRef.current = false;
      setLastUser('');
      setLog(prev => {
        const i = prev.map(e => e.kind === 'user').lastIndexOf(true);
        return i < 0 ? prev : prev.map((e, k) => (k === i ? { ...e, kind: 'ignored' as const, detail: 'não parecia ser comigo' } : e));
      });
      setAgentState(micRef.current?.active ? 'LISTENING' : 'IDLE');
      setStatusText(micRef.current?.active ? 'Ouvindo...' : 'Pronta.');
    });

    hub.onreconnecting(() => { setConnection('connecting'); setStatusText('Reconectando...'); });
    hub.onreconnected(() => { setConnection('online'); setStatusText('Reconectada.'); register(); });
    hub.onclose(() => { setConnection('offline'); setStatusText('Sem conexão com o núcleo.'); });

    let cancelled = false;
    const start = async () => {
      while (!cancelled) {
        try {
          await hub.start();
          await register();
          setConnection('online');
          if (!isApp) setStatusText('Pronta. Ative o microfone ou digite.'); // no aplicativo, quem diz é o modelo carregando
          return;
        } catch {
          setConnection('offline');
          setStatusText('Núcleo offline — tentando de novo...');
          await new Promise(r => setTimeout(r, 3000));
        }
      }
    };
    start();
    return () => { cancelled = true; hub.stop(); micRef.current?.stop(); speakerRef.current?.stop(); };
  }, [device, pushLog]);

  const answerPlace = useCallback(async (yes: boolean) => {
    setAskPlace(false);
    if (!yes) { refusedPlace.current = true; return; }
    try {
      const meters = await sendPosition(hubRef.current!);
      setStatusText(meters > 10000 ? 'Este aparelho só tem uma localização vaga. Me diga a sua cidade.' : 'Localização liberada. Pode perguntar de novo.');
    } catch { setStatusText('O navegador não informou a localização. Me diga a sua cidade.'); }
  }, []);

  // ── Microfone ───────────────────────────────────────────────────────────
  const startMic = useCallback(async () => {
    setMicError(null);
    if (isApp && !earRef.current.ready) {
      setAskVoice(true); // falta baixar, ou está baixando: o cartão mostra
      if (voiceRef.current?.phase === 'loading') setStatusText('Abrindo o ouvido. Só um instante...');
      return;
    }
    speakerRef.current?.unlock();
    if (!micRef.current) {
      micRef.current = new VoiceCapture({
        isAssistantSpeaking: () => speakerRef.current?.recentlySpoke ?? false,
        onLevel: l => { micLevelRef.current = l; },
        // Falar por cima NÃO corta a resposta na hora: o núcleo primeiro entende se era com ela
        // ("Sexta-Feira, ..." ou "para") e só então manda parar. Assim, conversa ao lado não a interrompe.
        onSpeechStart: () => {
          const hub = hubRef.current;
          if (hub?.state === CONNECTED && !speakerRef.current?.recentlySpoke) hub.send('SpeechStarted').catch(() => {});
          if (!busyRef.current && !speakerRef.current?.isSpeaking) setAgentState('LISTENING'); },
        onPartial: pcm => {
          const hub = hubRef.current;
          if (hub?.state === CONNECTED) hub.send('SendPartial', pcmToBase64(pcm)).catch(() => {});
        },
        isLive: () => isApp && earRef.current.live,
        onAudio: (pcm, first) => { hubRef.current?.send('SendAudio', pcmToBase64(pcm), first).catch(() => {}); },
        onDrop: () => { hubRef.current?.send('DropAudio').catch(() => {}); },
        onPause: pcm => {
          const hub = hubRef.current;
          if (hub?.state === CONNECTED) hub.send('SendPause', pcmToBase64(pcm)).catch(() => {});
        },
        onUtterance: (pcm, _ms, overSpeaker, paused) => {
          const hub = hubRef.current;
          if (hub?.state !== CONNECTED) return;
          (paused ? hub.invoke('SendPausedUtterance', pcmToBase64(pcm)) : hub.invoke('SendUtterance', pcmToBase64(pcm), overSpeaker)).catch(err => pushLog({ kind: 'notice', text: `Falha ao enviar áudio: ${err}` }));
        },
      });
    }
    try {
      await micRef.current.start();
      setMicOn(true);
      setAgentState('LISTENING');
      setStatusText('Ouvindo. Pode falar.');
      hubRef.current?.invoke('SetMicState', true).catch(() => {});
    } catch (e: any) {
      const msg = e?.name === 'NotAllowedError' ? isApp ? 'O microfone está bloqueado. Libere em Configurações do Android, Aplicativos, Sexta-feira, Permissões.' : 'Permissão do microfone negada.' : (e?.message ?? String(e));
      setMicError(msg);
      setStatusText(msg);
    }
  }, [pushLog]);

  const stopMic = useCallback(() => {
    micRef.current?.stop();
    setPartial('');
    setMicOn(false);
    if (!busyRef.current && !speakerRef.current?.isSpeaking) setAgentState('IDLE');
    setStatusText('Microfone desligado.');
    hubRef.current?.invoke('SetMicState', false).catch(() => {});
  }, []);

  // No celular, sair do aplicativo desliga o microfone; voltar liga de novo, se estava ligado. Ela termina de falar: "pesquisa X" abre o Google por cima.
  useEffect(() => {
    if (!isApp) return;
    let resume = false;
    const change = () => {
      if (document.hidden) { resume = micRef.current?.active ?? false; if (resume) stopMic(); }
      else if (resume) { resume = false; void startMic(); }
    };
    document.addEventListener('visibilitychange', change);
    return () => document.removeEventListener('visibilitychange', change);
  }, [startMic, stopMic]);

  const toggleMic = useCallback(() => (micRef.current?.active ? stopMic() : startMic()), [startMic, stopMic]);

  const sendText = useCallback((text: string) => {
    speakerRef.current?.unlock();
    speakerRef.current?.stop();
    hubRef.current?.invoke('SendText', text).catch(err => pushLog({ kind: 'notice', text: `Falha ao enviar: ${err}` }));
  }, [pushLog]);

  const interrupt = useCallback(() => {
    speakerRef.current?.stop();
    hubRef.current?.invoke('Interrupt').catch(() => {});
  }, []);

  const codeAction = useCallback(async (action: string): Promise<{ ok: boolean; text: string }> => {
    if (!hubRef.current) throw new Error('offline');
    return hubRef.current.invoke('CodeAction', action);
  }, []);

  const closeBrain = useCallback(() => { localStorage.setItem(LATER, '1'); setAskBrain(false); setChangeBrain(false); }, []);
  const [changeBrain, setChangeBrain] = useState(false); // já há um cérebro, mas a pessoa pediu para trocar a chave
  const openBrain = useCallback(() => { setAskBrain(true); setChangeBrain(true); }, []);
  const brainConnected = useCallback((message: string) => { setStatusText(message); setAskBrain(false); setChangeBrain(false); setKeyToPhone(!isApp); setSettingsVersion(v => v + 1); }, []);
  const [keyToPhone, setKeyToPhone] = useState(false); // acabou de cadastrar no computador: oferece levar para o celular

  const callApp = useCallback((method: string, ...args: unknown[]): Promise<any> =>
    hubRef.current?.invoke(method, ...args) ?? Promise.reject(new Error('offline')), []);

  const newConversation = useCallback(() => { hubRef.current?.invoke('NewConversation').catch(() => {}); }, []);
  const openConversation = useCallback((id: string) => { hubRef.current?.invoke('OpenConversation', id).catch(() => {}); }, []);

  /** Só neste navegador. */
  const setGoogleVoice = useCallback(async (on: boolean) => { chooseGoogleVoice(on); speakerRef.current?.stop(); await hubRef.current?.invoke('UseOwnVoice', on); }, []);

  return {
    device, connection, agentState, statusText, micOn, micError, level, lastUser: partial || lastUser, assistantText: partial ? '' : assistantText, log, devices, lastLatency,
    speaker: speakerRef.current!, setGoogleVoice, toggleMic, sendText, interrupt, conversation, newConversation, openConversation, brain, refreshBrain, askBrain, changeBrain, openBrain, closeBrain, brainConnected, keyToPhone, setKeyToPhone, settingsVersion,
    hub: () => hubRef.current, pageView,
    approval, askPlace, answerPlace, page, setPage, connecting, setConnecting, programmer, programmerOpen, setProgrammerOpen, codeAction,
    appModel, appVoice, askVoice, setAskVoice, appExtra, askExtra, setAskExtra, appUpdate, setAppUpdate, callApp,
  };
}
