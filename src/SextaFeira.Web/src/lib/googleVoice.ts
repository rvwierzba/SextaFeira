/**
 * A voz do Google que vem no Chrome. Só entra se a pessoa escolher, neste navegador: a voz padrão é a Erinome.
 * O Chrome manda o texto falado para o Google. O Firefox não tem esta voz.
 */
const KEY = 'sextafeira.voz';
const synth: SpeechSynthesis | undefined = window.speechSynthesis;

const find = (language: string) => synth?.getVoices().find(v => v.name.startsWith('Google') && v.lang.toLowerCase().startsWith(language === 'pt' ? 'pt-br' : language));

/** O navegador só entrega a lista de vozes um pouco depois de abrir. */
export async function hasGoogleVoice(): Promise<boolean> {
  if (!synth) return false;
  if (synth.getVoices().length === 0) await new Promise<void>(done => { const t = setTimeout(done, 2000); synth.addEventListener('voiceschanged', () => { clearTimeout(t); done(); }, { once: true }); });
  return !!find('pt');
}

export function wantsGoogleVoice(): boolean { try { return localStorage.getItem(KEY) === 'google'; } catch { return false; } }
export function chooseGoogleVoice(on: boolean) { try { if (on) localStorage.setItem(KEY, 'google'); else localStorage.removeItem(KEY); } catch { /* vale só até fechar a página */ } }

/** Fala uma frase e avisa quando acabou. As frases esperam a vez sozinhas, no navegador. */
export function sayWithGoogle(text: string, language: string, ended: () => void) {
  const voice = find(language);
  if (!synth || !voice) { ended(); return; }
  const u = new SpeechSynthesisUtterance(text);
  u.voice = voice;
  u.lang = voice.lang;
  let done = false;
  const end = () => { if (!done) { done = true; clearTimeout(limit); ended(); } };
  // Sem internet o Chrome às vezes nunca avisa que acabou, e o microfone ficaria esperando.
  let limit = window.setTimeout(end, 60000);
  u.onstart = () => { clearTimeout(limit); limit = window.setTimeout(end, 4000 + text.length * 150); };
  u.onend = end;
  u.onerror = end;
  synth.speak(u);
}

export function stopGoogleVoice() { synth?.cancel(); }
