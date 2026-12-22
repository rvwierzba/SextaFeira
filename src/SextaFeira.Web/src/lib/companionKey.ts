const STORE = 'sexta-ajudante';

/** A chave guardada neste navegador, se o ajudante já o liberou. */
export const savedCompanionKey = () => localStorage.getItem(STORE);

/** Chave que o ajudante entrega a este navegador em "/#ajudante=...". Sai do endereço assim que é guardada. */
export function takeCompanionKey(): string | null {
  const given = /^#ajudante=([0-9A-Fa-f]{32,128})$/.exec(window.location.hash)?.[1];
  if (given) {
    localStorage.setItem(STORE, given);
    history.replaceState(null, '', window.location.pathname + window.location.search);
  }
  return localStorage.getItem(STORE);
}
