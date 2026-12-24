import React, { useCallback, useEffect, useRef, useState } from 'react';
import { ChevronDown, Music, Pause, Play, SkipBack, SkipForward, Volume2 } from 'lucide-react';

interface Now { playing: boolean; title: string; artist: string; cover?: string | null; progressMs: number; durationMs: number; volume?: number | null; device: string }

const EVERY = 5000, IDLE = 30000; // com música, sem música

/** O que toca no Spotify, com os botões. Os mesmos comandos funcionam por voz. */
export const MiniPlayer: React.FC<{ hidden: boolean; version: unknown }> = ({ hidden, version }) => {
  const [now, setNow] = useState<Now | null>(null);
  const [open, setOpen] = useState(true);
  const [volume, setVolume] = useState<number | null>(null);
  const [error, setError] = useState<string | null>(null);
  const timer = useRef<number | undefined>(undefined);
  const dragging = useRef(false);

  const look = useCallback(async () => {
    clearTimeout(timer.current);
    let playing = false;
    if (!document.hidden) {
      try {
        const body = await fetch('/api/player').then(r => r.json());
        setNow(body.now ?? null);
        if (!dragging.current) setVolume(body.now?.volume ?? null);
        playing = !!body.now;
      } catch { /* sem conexão: tenta na próxima */ }
    }
    timer.current = window.setTimeout(look, playing ? EVERY : IDLE);
  }, []);

  useEffect(() => {
    void look();
    const back = () => { if (!document.hidden) void look(); };
    document.addEventListener('visibilitychange', back);
    return () => { clearTimeout(timer.current); document.removeEventListener('visibilitychange', back); };
  }, [look, version]); // version: ela acabou de responder, e pode ter mexido na música

  const act = async (action: string, amount = 0) => {
    setError(null);
    if (action === 'play' || action === 'pause') setNow(n => n && { ...n, playing: action === 'play' });
    try {
      const r = await fetch('/api/player', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ action, amount }) });
      if (!r.ok) setError((await r.json()).error ?? 'O Spotify não respondeu.');
    } catch { setError('Sem conexão com o núcleo.'); }
    clearTimeout(timer.current);
    timer.current = window.setTimeout(look, 600); // o Spotify leva um instante para mostrar a mudança
  };

  if (hidden || !now) return null;
  if (!open) return <button type="button" className="hud-player-chip" onClick={() => setOpen(true)} aria-label={`Mostrar a música: ${now.title}`}><Music size={16} aria-hidden /></button>;
  return (
    <section className="hud-player" aria-label="Spotify">
      {now.cover ? <img src={now.cover} alt="" width={44} height={44} referrerPolicy="no-referrer" /> : <span className="hud-player-blank"><Music size={18} aria-hidden /></span>}
      <div className="hud-player-what">
        <strong title={now.title}>{now.title}</strong>
        <span title={now.artist}>{error ?? now.artist}</span>
        <progress value={now.progressMs} max={now.durationMs || 1} aria-label="Andamento da música" />
      </div>
      <div className="hud-player-keys">
        <button type="button" onClick={() => void act('previous')} aria-label="Música anterior"><SkipBack size={18} aria-hidden /></button>
        <button type="button" onClick={() => void act(now.playing ? 'pause' : 'play')} aria-label={now.playing ? 'Pausar' : 'Tocar'}>{now.playing ? <Pause size={20} aria-hidden /> : <Play size={20} aria-hidden />}</button>
        <button type="button" onClick={() => void act('next')} aria-label="Próxima música"><SkipForward size={18} aria-hidden /></button>
      </div>
      {volume !== null && (
        <label className="hud-player-volume"><Volume2 size={16} aria-hidden />
          <input type="range" min={0} max={100} value={volume} aria-label="Volume"
            onChange={e => { dragging.current = true; setVolume(+e.target.value); }}
            onPointerUp={e => { dragging.current = false; void act('volume', +e.currentTarget.value); }}
            onKeyUp={e => { dragging.current = false; if (e.key.startsWith('Arrow')) void act('volume', +e.currentTarget.value); }} />
        </label>
      )}
      <button type="button" className="hud-player-hide" onClick={() => setOpen(false)} aria-label="Esconder a música"><ChevronDown size={16} aria-hidden /></button>
    </section>
  );
};
