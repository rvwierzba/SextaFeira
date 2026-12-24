/** O que vai no QR code que leva a chave do computador para o celular. */
const MARK = 'sexta-chave:1:';
export const toCode = (key: string) => MARK + key;
export const fromCode = (text: string): string | null => text.startsWith(MARK) ? text.slice(MARK.length) : null;
