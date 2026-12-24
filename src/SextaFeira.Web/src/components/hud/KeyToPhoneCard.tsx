import React, { useEffect, useState } from 'react';
import { Smartphone, X } from 'lucide-react';
import qrcode from 'qrcode-generator';
import { toCode } from '../../lib/phoneKey';

const SHOWN_FOR = 60;

const Code: React.FC<{ text: string }> = ({ text }) => {
  const qr = qrcode(0, 'L'); // menos correção, menos quadradinhos: na tela não há sujeira nem dobra
  qr.addData(text);
  qr.make();
  const n = qr.getModuleCount();
  let path = '';
  for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) if (qr.isDark(y, x)) path += `M${x + 4} ${y + 4}h1v1h-1z`;
  return <svg className="hud-qr" viewBox={`0 0 ${n + 8} ${n + 8}`} role="img" aria-label="QR code com as chaves" shapeRendering="crispEdges"><path d={path} /></svg>;
};

/** Passa a chave e os serviços para o aplicativo pela câmera: nada viaja pela rede nem fica guardado no navegador. */
export const KeyToPhoneCard: React.FC<{ onClose: () => void }> = ({ onClose }) => {
  const [code, setCode] = useState<string | null>(null);
  const [left, setLeft] = useState(0);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!code) return;
    if (left <= 0) { setCode(null); return; }
    const timer = setTimeout(() => setLeft(left - 1), 1000);
    return () => clearTimeout(timer);
  }, [code, left]);

  const show = async () => {
    setError(null);
    try {
      const r = await fetch('/api/connections/phone', { method: 'POST' });
      const body = await r.json();
      if (!r.ok) throw new Error(body.error ?? 'Não consegui mostrar o código.');
      setLeft(SHOWN_FOR);
      setCode(toCode(body.pass));
    } catch (e: any) { setError(e.message ?? String(e)); }
  };

  return (
    <section className="hud-panel hud-setup-card" aria-labelledby="phone-key-title">
      <button type="button" className="hud-card-close" onClick={onClose} aria-label="Fechar"><X size={16} /></button>
      <h2 id="phone-key-title"><Smartphone size={18} aria-hidden /> Levar para o celular</h2>
      <p>Leva a chave do Gemma e os serviços já conectados aqui. No aplicativo, abra <strong>Serviços</strong> e toque em <strong>Trazer do computador</strong>.</p>
      {code ? (
        <>
          <Code text={code} />
          <p className="hud-setup-note" role="timer">Some em {left} s. Não deixe outra pessoa fotografar: quem lê este código entra nas suas contas.</p>
        </>
      ) : <button type="button" className="hud-wide-btn" onClick={() => void show()}>Mostrar o código</button>}
      {error && <p role="alert" className="hud-setup-error">{error}</p>}
    </section>
  );
};
