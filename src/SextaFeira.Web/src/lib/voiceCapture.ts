import type { MicVAD } from '@ricky0123/vad-web';
import { MicCapture, type MicCaptureOptions, toPcm16 } from './micCapture';

const MAX_UTTERANCE_MS = 28000; // o Whisper trabalha com janelas de até 30 s
const PARTIAL_EVERY_FRAMES = 16; // ~0,5 s
const PARTIAL_MAX_FRAMES = 312;  // a legenda provisória usa só os últimos ~10 s
const PRE_ROLL_FRAMES = 13;      // ~400 ms
const PAUSE_FRAMES = 6;          // ~200 ms sem voz: já vale entender o que foi dito
const LIVE_FRAMES = 4;           // ~130 ms por pedaço ao vivo
const FRAME_MS = 32; // 512 amostras a 16 kHz

/**
 * Captura de voz com o Silero VAD: uma rede neural pequena que distingue VOZ de barulho (teclado, ventilador,
 * porta), em vez de reagir ao volume. Se não carregar neste navegador, usa o detector por volume (MicCapture).
 */
export class VoiceCapture {
  private vad: MicVAD | null = null;
  private stream: MediaStream | null = null;
  private fallback: MicCapture | null = null;
  private framesInSpeech = 0;
  private inSpeech = false;
  private heard: Float32Array[] = []; // áudio da fala, para a legenda provisória e para a pausa
  private quiet = 0; // quadros seguidos sem voz
  private paused = false; // o que foi dito até a pausa já foi enviado, e depois só veio silêncio
  private overSpeaker = false;
  private strict = false;
  private starting = false;
  private live: Float32Array[] | null = null; // som ainda não enviado ao ouvido que escuta ao vivo

  constructor(private readonly opts: MicCaptureOptions) {}

  get active() { return this.stream !== null || (this.fallback?.active ?? false); }
  /** A pessoa está no meio de uma fala. */
  get hearing() { return this.inSpeech; }
  get usingFallback() { return this.fallback !== null; }

  async start(): Promise<void> {
    if (this.active || this.starting) return;
    this.starting = true;
    try {
      if (!navigator.mediaDevices?.getUserMedia) {
        throw new Error(window.isSecureContext
          ? 'Este navegador não permite acesso ao microfone.'
          : 'O microfone só funciona em HTTPS. Abra pelo endereço https://<ip-do-pc>:5001.');
      }
      // Pede o microfone antes: se a permissão for negada, o erro é claro e não caímos no plano B à toa.
      this.stream = await navigator.mediaDevices.getUserMedia({
        audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true, channelCount: 1 },
      });
      try {
        await this.startNeural();
      } catch (e) {
        console.warn('Silero VAD indisponível; usando detecção por volume.', e);
        this.releaseStream();
        this.fallback = new MicCapture(this.opts);
        await this.fallback.start();
      }
    } finally { this.starting = false; }
  }

  private async startNeural() {
    const { MicVAD } = await import('@ricky0123/vad-web');
    this.vad = await MicVAD.new({
      model: 'v5',
      baseAssetPath: '/vad/',
      onnxWASMBasePath: '/vad/',
      ortConfig: ort => { ort.env.logLevel = 'error'; ort.env.wasm.numThreads = 1; },
      startOnLoad: false,
      getStream: async () => this.stream!,
      pauseStream: async () => {},
      resumeStream: async () => this.stream!,
      positiveSpeechThreshold: 0.5,
      negativeSpeechThreshold: 0.35,
      redemptionMs: 500,   // pausa que encerra a frase (o núcleo junta se a pessoa continuar)
      preSpeechPadMs: 400, // não corta a primeira sílaba
      minSpeechMs: 250,
      submitUserSpeechOnPause: true,
      onFrameProcessed: (p, frame) => { this.onFrame(frame); this.collectPartial(frame, p.isSpeech > 0.35); },
      onSpeechStart: () => { this.startLive(); this.inSpeech = true; this.overSpeaker = this.opts.isAssistantSpeaking?.() ?? false; this.framesInSpeech = 0; this.quiet = 0; this.paused = false; },
      onSpeechRealStart: () => this.opts.onSpeechStart?.(1),
      onVADMisfire: () => { this.inSpeech = false; if (this.live) { this.live = null; this.opts.onDrop?.(); } },
      onSpeechEnd: audio => {
        this.inSpeech = false;
        this.sendLive();
        this.live = null;
        this.opts.onUtterance(toPcm16([audio]), audio.length / 16, this.overSpeaker, this.paused);
        this.paused = false;
      },
    });
    await this.vad.start();
  }

  private onFrame(frame: Float32Array) {
    let sum = 0;
    for (let i = 0; i < frame.length; i++) sum += frame[i] * frame[i];
    this.opts.onLevel?.(Math.min(1, Math.sqrt(sum / frame.length) * 12));

    // Enquanto ela fala, exige mais certeza de que há voz: sobra eco do alto-falante no microfone.
    const strict = this.opts.isAssistantSpeaking?.() ?? false;
    if (strict !== this.strict) {
      this.strict = strict;
      this.vad?.setOptions({ positiveSpeechThreshold: strict ? 0.8 : 0.5, negativeSpeechThreshold: strict ? 0.6 : 0.35 });
    }

    if (this.inSpeech && ++this.framesInSpeech * FRAME_MS >= MAX_UTTERANCE_MS) {
      this.framesInSpeech = 0;
      const vad = this.vad;
      void vad?.pause().then(() => { if (this.vad === vad) return vad.start(); }); // pausar entrega o que já foi dito
    }
  }

  /** Começa pelo que já foi dito antes de o detector ter certeza: sem isso, some a primeira sílaba. */
  private startLive() {
    this.live = this.opts.isLive?.() ? [] : null;
    if (this.live) this.opts.onAudio?.(toPcm16(this.heard), true);
  }

  private sendLive() {
    if (!this.live?.length) return;
    this.opts.onAudio?.(toPcm16(this.live), false);
    this.live = [];
  }

  private collectPartial(frame: Float32Array, voiced: boolean) {
    this.heard.push(frame.slice());
    if (this.live && this.inSpeech && this.live.push(frame.slice()) >= LIVE_FRAMES) this.sendLive();
    const max = this.inSpeech ? MAX_UTTERANCE_MS / FRAME_MS + PRE_ROLL_FRAMES : PRE_ROLL_FRAMES;
    if (this.heard.length > max) this.heard.splice(0, this.heard.length - max);
    // Na pausa não envia: a transcrição final já vem e não pode ficar esperando a provisória.
    if (this.inSpeech && !this.live && voiced && !this.overSpeaker && this.framesInSpeech > 0 && this.framesInSpeech % PARTIAL_EVERY_FRAMES === 0)
      this.opts.onPartial?.(toPcm16(this.heard.slice(-PARTIAL_MAX_FRAMES)));
    if (!this.inSpeech || this.live) return;
    this.quiet = voiced ? 0 : this.quiet + 1;
    if (voiced) this.paused = false;
    if (this.quiet === PAUSE_FRAMES && !this.overSpeaker && this.framesInSpeech * FRAME_MS > 400) { this.paused = true; this.opts.onPause?.(toPcm16(this.heard)); }
  }

  stop() {
    this.fallback?.stop();
    this.fallback = null;
    const vad = this.vad;
    this.vad = null;
    this.inSpeech = false;
    if (this.live) { this.live = null; this.opts.onDrop?.(); }
    this.strict = false;
    this.heard = [];
    void vad?.destroy().catch(() => {});
    this.releaseStream();
    this.opts.onLevel?.(0);
  }

  private releaseStream() {
    this.stream?.getTracks().forEach(t => t.stop());
    this.stream = null;
  }
}
