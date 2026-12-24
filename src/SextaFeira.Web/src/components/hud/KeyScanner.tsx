import React, { useEffect, useRef, useState } from 'react';
import jsQR from 'jsqr';
import { fromCode } from '../../lib/phoneKey';

/** Lê com a câmera o código que o computador mostra. A imagem é lida aqui e não é guardada. O código é denso: alterna a imagem inteira com a reduzida, que é mais rápida. */
const KeyScanner: React.FC<{ onKey: (key: string) => void; onCancel: () => void }> = ({ onKey, onCancel }) => {
  const video = useRef<HTMLVideoElement>(null);
  const found = useRef(onKey);
  found.current = onKey;
  const [error, setError] = useState<string | null>(null);
  const [other, setOther] = useState(false);

  useEffect(() => {
    let stream: MediaStream | undefined, timer: number | undefined, over = false, whole = false;
    const canvas = document.createElement('canvas');
    const pen = canvas.getContext('2d', { willReadFrequently: true })!;
    const look = () => {
      const v = video.current;
      if (over || !v) return;
      if (v.videoWidth) {
        const scale = Math.min(1, (whole ? 1920 : 900) / Math.max(v.videoWidth, v.videoHeight));
        whole = !whole;
        canvas.width = Math.round(v.videoWidth * scale); canvas.height = Math.round(v.videoHeight * scale);
        pen.drawImage(v, 0, 0, canvas.width, canvas.height);
        const code = jsQR(pen.getImageData(0, 0, canvas.width, canvas.height).data, canvas.width, canvas.height, { inversionAttempts: 'dontInvert' });
        const key = code && fromCode(code.data);
        if (key) { over = true; found.current(key); return; }
        if (code) setOther(true);
      }
      timer = window.setTimeout(look, 150);
    };
    navigator.mediaDevices.getUserMedia({ video: { facingMode: 'environment', width: { ideal: 1920 }, height: { ideal: 1080 } } })
      .then(async s => {
        stream = s;
        if (over) { s.getTracks().forEach(t => t.stop()); return; }
        video.current!.srcObject = s;
        await video.current!.play();
        look();
      })
      .catch(e => setError(e.name === 'NotAllowedError' ? 'O Android não liberou a câmera. Permita nas configurações do aplicativo e tente de novo.' : 'Não consegui abrir a câmera.'));
    return () => { over = true; clearTimeout(timer); stream?.getTracks().forEach(t => t.stop()); };
  }, []);

  return (
    <>
      <p>No computador, abra Configurações, toque em <strong>Levar para o celular</strong> e aponte a câmera.</p>
      {error ? <p role="alert" className="hud-setup-error">{error}</p> : <video ref={video} className="hud-scanner" playsInline muted aria-label="Câmera" />}
      {other && !error && <p role="status" className="hud-setup-note">Este é outro código. Procure o da Sexta-feira.</p>}
      <button type="button" className="hud-wide-btn" onClick={onCancel}>Voltar</button>
    </>
  );
};

export default KeyScanner;
