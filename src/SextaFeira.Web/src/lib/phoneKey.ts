/** O que vai no QR code que leva a chave e os serviços do computador para o celular. */
const MARK = 'sexta-chave:2:';
export const toCode = (pass: string) => MARK + pass;
export const fromCode = (text: string): string | null => text.startsWith(MARK) ? text.slice(MARK.length) : null;

/** No aplicativo: guarda o que o código trouxe. Devolve o que dizer à pessoa. */
export const receive = async (pass: string): Promise<string> => {
  const r = await fetch('/api/connections/receive', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ pass }) });
  const body = await r.json();
  if (!r.ok) throw new Error(body.error ?? 'Não consegui guardar.');
  return body.message;
};
