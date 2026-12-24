/**
 * Fala da assistente neste dispositivo.
 * Emenda os pedaços de áudio que chegam do servidor, sem intervalo entre eles, para ela começar a falar antes de a
 * frase ficar pronta. Sem áudio fica a legenda. Só fala com a voz do Google se a pessoa a escolheu (googleVoice.ts).
 */
import { sayWithGoogle, stopGoogleVoice } from './googleVoice';

/** Som pronto, ou o texto para o navegador falar. */
export type Piece = string | { text: string; language: string };
interface QueueItem { seq: number; piece: Piece; }

export interface SpeakerOptions {
  onSpeakingChange: (speaking: boolean) => void;
  onLevel?: (level: number) => void;
  /** Chamado quando toda a resposta do turno terminou de tocar. */
  onTurnPlaybackFinished?: () => void;
}

const LEAD = 0.08; // folga para o primeiro pedaço, em segundos

export class Speaker {
  private queue: QueueItem[] = [];
  private nextSeq = 0;
  private playing = false;
  private turnId: string | null = null;
  private turnDone = false;
  private expected = 0;
  private context: AudioContext | null = null;
  private readonly sources = new Set<AudioBufferSourceNode>();
  private playUntil = 0;
  private saying = 0; // frases na voz do navegador
  private round = 0; // cada parada invalida os avisos das frases antigas
  private guard: number | null = null;
  private endedAt = 0;
  private levelTimer: number | null = null;
  muted = false;

  constructor(private readonly opts: SpeakerOptions) {}

  get isSpeaking() { return this.playing; }
  /** Falando agora ou há instantes: o eco ainda pode estar chegando ao microfone. */
  get recentlySpoke() { return this.playing || performance.now() - this.endedAt < 500; }

  /** Destrava o áudio (o navegador só libera o som dentro de um toque ou clique). */
  unlock() {
    this.context ??= new AudioContext();
    if (this.context.state !== 'running') this.context.resume().catch(() => {});
  }

  enqueue(turnId: string, seq: number, piece: Piece) {
    if (this.muted) return;
    if (this.turnId !== turnId) {
      this.stop();
      this.turnId = turnId;
      this.turnDone = false;
      this.expected = 0;
    }
    this.queue.push({ seq, piece });
    this.queue.sort((a, b) => a.seq - b.seq);
    this.pump();
  }

  /** O servidor avisou que o turno acabou e quantos pedaços foram enviados. */
  finishTurn(turnId: string, count: number) {
    if (this.turnId !== turnId) {
      if (count === 0) this.opts.onTurnPlaybackFinished?.();
      return;
    }
    this.turnDone = true;
    this.expected = count;
    this.checkFinished();
  }

  stop() {
    this.queue = [];
    this.nextSeq = 0;
    this.turnId = null;
    this.silence();
  }

  private pump() {
    this.unlock();
    const context = this.context!;
    while (this.queue[0]?.seq === this.nextSeq) {
      const item = this.queue.shift()!;
      this.nextSeq++;
      if (typeof item.piece !== 'string') {
        const round = this.round;
        this.saying++;
        this.setPlaying(true);
        sayWithGoogle(item.piece.text, item.piece.language, () => { if (round === this.round && --this.saying === 0) this.finished(); });
        continue;
      }
      const source = context.createBufferSource();
      source.buffer = decode(context, item.piece);
      source.connect(context.destination);
      // Logo depois do pedaço anterior; se ele já acabou (computador ocupado), quase agora.
      const at = this.playUntil > context.currentTime ? this.playUntil : context.currentTime + LEAD;
      this.playUntil = at + source.buffer.duration;
      source.onended = () => { this.sources.delete(source); if (this.sources.size === 0) this.finished(); };
      this.sources.add(source);
      source.start(at);
      this.setPlaying(true);
      this.watch();
    }
  }

  /** Com o som bloqueado pelo navegador, o relógio do áudio não anda e o fim nunca chegaria. */
  private watch() {
    if (this.guard) clearTimeout(this.guard);
    this.guard = window.setTimeout(() => {
      if (this.sources.size === 0) return;
      if (this.context?.state === 'running' && this.playUntil > this.context.currentTime) this.watch();
      else { this.silence(); this.checkFinished(); }
    }, Math.max(0, this.playUntil - this.context!.currentTime) * 1000 + 1500);
  }

  private silence() {
    if (this.guard) { clearTimeout(this.guard); this.guard = null; }
    for (const s of this.sources) { s.onended = null; s.stop(); s.disconnect(); }
    this.sources.clear();
    if (this.saying > 0) { this.saying = 0; stopGoogleVoice(); }
    this.round++;
    this.playUntil = 0;
    this.setPlaying(false);
  }

  private finished() {
    this.setPlaying(false);
    this.checkFinished();
  }

  private checkFinished() {
    if (this.turnDone && !this.playing && this.nextSeq >= this.expected) {
      this.turnDone = false;
      this.opts.onTurnPlaybackFinished?.();
    }
  }

  private setPlaying(p: boolean) {
    if (this.playing === p) return;
    this.playing = p;
    if (!p) this.endedAt = performance.now();
    this.opts.onSpeakingChange(p);
    if (this.levelTimer) { clearInterval(this.levelTimer); this.levelTimer = null; }
    if (p && this.opts.onLevel) {
      // Envoltória simulada, para a esfera reagir à fala.
      let t = 0;
      this.levelTimer = window.setInterval(() => {
        t += 0.25;
        this.opts.onLevel!(0.35 + 0.3 * Math.abs(Math.sin(t * 2.3)) * (0.6 + 0.4 * Math.random()));
      }, 60);
    } else this.opts.onLevel?.(0);
  }
}

/** WAV PCM 16-bit mono do servidor. Decodificar aqui, na hora, mantém a ordem e evita estalos entre os pedaços. */
function decode(context: AudioContext, base64: string): AudioBuffer {
  const bytes = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
  const view = new DataView(bytes.buffer);
  const samples = (bytes.length - 44) >> 1;
  const buffer = context.createBuffer(1, samples, view.getUint32(24, true));
  const channel = buffer.getChannelData(0);
  for (let i = 0; i < samples; i++) channel[i] = view.getInt16(44 + 2 * i, true) / 32768;
  return buffer;
}
