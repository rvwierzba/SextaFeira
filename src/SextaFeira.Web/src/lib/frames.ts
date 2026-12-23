/** Quadros por segundo da esfera em cada estado, para as medidas do aplicativo. */
const seen = new Map<string, { frames: number; seconds: number }>();

export function countFrame(state: string, passed: number) {
  if (passed <= 0 || passed > 0.5) return; // a tela estava escondida
  const s = seen.get(state) ?? { frames: 0, seconds: 0 };
  s.frames++; s.seconds += passed;
  seen.set(state, s);
}

const NAMES: Record<string, string> = { IDLE: 'parada', LISTENING: 'ouvindo', THINKING: 'pensando', EXECUTING: 'executando', SPEAKING: 'falando' };
export const frameReport = () => 'quadros por segundo: ' + [...seen].map(([k, s]) => `${NAMES[k] ?? k} ${Math.round(s.frames / s.seconds)}`).join(', ');
