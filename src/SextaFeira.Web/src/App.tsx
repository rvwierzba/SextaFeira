import React, { useState } from 'react';
import { Code2, Plug, Settings, MessagesSquare } from 'lucide-react';
import { HologramCoreCanvas } from './components/3d/HologramCoreCanvas';
import { ConversationLog, HudStatusBar } from './components/hud/ConsoleAndStatusWidgets';
import { HolographicSubtitles } from './components/hud/HolographicSubtitles';
import { VoiceCapsulePill } from './components/hud/VoiceCapsulePill';
import { SettingsPanel } from './components/hud/SettingsPanel';
import { BrainSetupCard } from './components/hud/BrainSetupCard';
import { KeyToPhoneCard } from './components/hud/KeyToPhoneCard';
import { ModelPicker } from './components/hud/ModelPicker';
import { ApprovalCard } from './components/hud/ApprovalCard';
import { ServicesPanel } from './components/hud/ServicesPanel';
import { ProgrammerCard } from './components/hud/ProgrammerCard';
import { AppModelCard, AppSettings, AppVoiceCard, AppExtraCard, AppUpdateBar } from './components/hud/AppCards';
import { PageWindow } from './components/hud/PageWindow';
import { MiniPlayer } from './components/hud/MiniPlayer';
import { useAssistant } from './hooks/useAssistant';
import { isApp } from './lib/core';

export const App: React.FC = () => {
  const a = useAssistant();
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [logOpen, setLogOpen] = useState(false);

  const isSpeaking = a.agentState === 'SPEAKING';
  const isThinking = a.agentState === 'THINKING' || a.agentState === 'EXECUTING';
  const engineLabel = a.lastLatency ? `${a.lastLatency.engine} · ${a.lastLatency.model}` : 'núcleo local';

  const offerBrain = a.brain && a.askBrain && (!a.brain.cloud || a.changeBrain) && (a.brain.canConfigure || !a.brain.ready) && !logOpen && !settingsOpen && !a.approval && !a.connecting;

  return (
    <div className="hud-viewport">
      <HologramCoreCanvas state={a.agentState} level={a.level} />

      <VoiceCapsulePill
        isListening={a.micOn}
        level={a.level}
        agentState={a.agentState}
        onToggleVoice={a.toggleMic}
        interimTranscript={a.micError ?? undefined}
      />

      <div className="hud-top-actions">
        <ModelPicker version={a.settingsVersion} online={a.connection === 'online'} />
        <button className="hud-dock-toggle-btn" onClick={() => setLogOpen(o => !o)} aria-label="Conversa" aria-expanded={logOpen} style={{ borderRadius: 20, padding: '7px 14px' }}>
          <MessagesSquare size={13} /> <span className="hud-hide-mobile">CONVERSA</span>
        </button>
        {a.programmer?.connected && (
          <button className="hud-dock-toggle-btn" onClick={() => a.setProgrammerOpen(!a.programmerOpen)} aria-label="Mudanças no código" aria-expanded={a.programmerOpen} style={{ borderRadius: 20, padding: '7px 14px' }}>
            <Code2 size={13} /> <span className="hud-hide-mobile">{a.programmer.phase ? 'PROGRAMANDO' : 'CÓDIGO'}</span>
          </button>
        )}
        <button className="hud-dock-toggle-btn" onClick={() => a.setConnecting(a.connecting ? null : 'todos')} aria-label="Serviços" aria-expanded={!!a.connecting} style={{ borderRadius: 20, padding: '7px 14px' }}>
          <Plug size={13} /> <span className="hud-hide-mobile">SERVIÇOS</span>
        </button>
        <button className="hud-dock-toggle-btn" onClick={() => setSettingsOpen(true)} aria-label="Configurações" style={{ borderRadius: 20, padding: '7px 14px' }}>
          <Settings size={13} /> <span className="hud-hide-mobile">CONFIGURAÇÕES</span>
        </button>
      </div>

      <div className={`hud-dock-wing hud-dock-right ${logOpen ? '' : 'collapsed'}`}>
        <ConversationLog entries={a.log} conversation={a.conversation} onNew={a.newConversation} onOpen={a.openConversation} />
      </div>

      {offerBrain && <BrainSetupCard ready={a.brain!.ready} canConfigure={a.brain!.canConfigure} onReady={a.brainConnected} onClose={a.closeBrain} />}
      {a.keyToPhone && a.brain?.canShareKey && !offerBrain && !settingsOpen && !a.approval && !a.connecting && <KeyToPhoneCard onClose={() => a.setKeyToPhone(false)} />}

      {a.connecting && !a.approval && <ServicesPanel key={a.connecting} focus={a.connecting} programmer={a.programmer} onAct={a.codeAction} onClose={() => a.setConnecting(null)} />}
      {a.programmer && a.programmerOpen && !a.approval && !a.connecting && <ProgrammerCard view={a.programmer} onAct={a.codeAction} onClose={() => a.setProgrammerOpen(false)} />}
      {a.askPlace && !a.approval && !a.connecting && !a.page && (
        <section className="hud-panel hud-setup-card" aria-labelledby="place-title">
          <h2 id="place-title">Posso usar a sua localização?</h2>
          <p>Serve para a previsão do tempo e para dizer onde você está. A posição exata não fica gravada.</p>
          <div className="hud-approval-actions">
            <button type="button" className="hud-approval-no" onClick={() => a.answerPlace(false)}>Agora não</button>
            <button type="button" onClick={() => a.answerPlace(true)}>Permitir</button>
          </div>
        </section>
      )}
      {a.page && !a.approval && !a.connecting && (
        <section className="hud-panel hud-setup-card" aria-labelledby="page-title">
          <h2 id="page-title">{a.page.url.startsWith('https://www.google.com/search') ? 'Pesquisando' : 'Abrir'}: {a.page.title}</h2>
          <p>O navegador bloqueou a janela. Libere os pop-ups deste endereço para ela abrir sozinha.</p>
          <div className="hud-approval-actions">
            <button type="button" className="hud-approval-no" onClick={() => a.setPage(null)}>Fechar</button>
            <button type="button" onClick={() => { window.open(a.page!.url, '_blank', 'noopener'); a.setPage(null); }}>{a.page.url.startsWith('https://www.google.com/search') ? 'Ver no Google' : 'Abrir a página'}</button>
          </div>
        </section>
      )}
      {a.pageView?.open && <PageWindow view={a.pageView} hub={a.hub} hidden={settingsOpen || logOpen || !!a.connecting || !!a.approval || !!offerBrain || a.programmerOpen || a.keyToPhone || a.askPlace} />}
      {a.approval && <ApprovalCard request={a.approval} onAnswer={a.sendText} />}

      <div className="hud-subtitles-anchor">
        <HolographicSubtitles
          lastUserSpeech={a.lastUser}
          lastAiResponse={a.assistantText}
          isListening={a.micOn}
          isSpeaking={isSpeaking}
          isThinking={isThinking}
          activeProvider={engineLabel}
        />
        <MiniPlayer hidden={settingsOpen || logOpen || !!a.connecting || !!a.approval || !!offerBrain} version={a.lastLatency} />
      </div>

      <HudStatusBar
        statusText={a.statusText}
        agentState={a.agentState}
        micOn={a.micOn}
        connection={a.connection}
        latency={a.lastLatency}
        onToggleVoice={a.toggleMic}
        onSendTextMessage={a.sendText}
        onInterrupt={a.interrupt}
      />

      {a.appModel && !settingsOpen && !offerBrain && <AppModelCard model={a.appModel} call={a.callApp} onBrain={a.openBrain} />}
      {a.appVoice && a.askVoice && !offerBrain && !settingsOpen && !logOpen && !a.approval && (a.appModel?.phase === 'ready' || a.appModel?.phase === 'reading') && <AppVoiceCard voice={a.appVoice} call={a.callApp} onClose={() => a.setAskVoice(false)} />}
      {a.appExtra && a.askExtra && !offerBrain && a.appVoice?.phase === 'ready' && !settingsOpen && !logOpen && !a.approval && a.appModel?.phase === 'ready' && <AppExtraCard extra={a.appExtra} call={a.callApp} onClose={() => a.setAskExtra(false)} />}
      {a.appUpdate && <AppUpdateBar update={a.appUpdate} call={a.callApp} onClose={() => a.setAppUpdate(null)} />}
      {isApp ? settingsOpen && <AppSettings call={a.callApp} speaker={a.speaker} onClose={() => setSettingsOpen(false)} onBrain={() => { setSettingsOpen(false); a.openBrain(); }} onServices={() => { setSettingsOpen(false); a.setConnecting('todos'); }} /> : <SettingsPanel open={settingsOpen} onClose={() => { setSettingsOpen(false); a.refreshBrain(); }} speaker={a.speaker} setGoogleVoice={a.setGoogleVoice} devices={a.devices} deviceName={a.device.name}
        onPhone={() => { setSettingsOpen(false); a.setKeyToPhone(true); }} onBrain={() => { setSettingsOpen(false); a.openBrain(); }} onConnect={id => { setSettingsOpen(false); a.setConnecting(id); }} />}
    </div>
  );
};
