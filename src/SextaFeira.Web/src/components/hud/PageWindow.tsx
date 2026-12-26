import React, { useEffect, useRef } from 'react';
import { ArrowLeft, ExternalLink, LoaderCircle, Maximize2, Minimize2, RotateCw, X } from 'lucide-react';
import { isApp, type Hub } from '../../lib/core';

export interface PageView { open: boolean; url: string; title: string; loading: boolean; wide: boolean }

const KEYS = ['Enter', 'Backspace', 'Tab', 'Escape', 'Delete', 'ArrowLeft', 'ArrowUp', 'ArrowRight', 'ArrowDown', 'PageUp', 'PageDown', 'Home', 'End'];
const host = (url: string) => { try { return new URL(url).host.replace(/^www\./, ''); } catch { return ''; } };

/**
 * A página que ela abriu. No aplicativo, um navegador do Android ocupa o espaço reservado aqui. Na web, chega a imagem do
 * navegador que o ajudante comanda, e o mouse e o teclado voltam para ele.
 */
export const PageWindow: React.FC<{ view: PageView; hub: () => Hub | null; hidden: boolean }> = ({ view, hub, hidden }) => {
  const box = useRef<HTMLDivElement>(null);
  const image = useRef<HTMLImageElement>(null);
  const wheel = useRef({ x: 0, y: 0, delta: 0, timer: 0 });
  const touch = useRef<{ y: number; moved: boolean } | null>(null);
  const send = (method: string, ...args: unknown[]) => { hub()?.send(method, ...args).catch(() => {}); };
  const press = (action: string) => send('PageButton', action);

  // Diz onde está o espaço da página, e de novo a cada mudança de tamanho (teclado aberto, celular virado).
  useEffect(() => {
    const el = box.current;
    if (!el) return;
    let last = '';
    const tell = () => {
      const r = el.getBoundingClientRect();
      const place = hidden ? [0, 0, 0, 0] : [r.left, r.top, r.width, r.height].map(Math.round);
      if (place.join() !== last) { last = place.join(); send('PagePlace', ...place); }
    };
    tell();
    const watch = new ResizeObserver(tell);
    watch.observe(el);
    window.addEventListener('resize', tell);
    return () => { watch.disconnect(); window.removeEventListener('resize', tell); };
  }, [hidden, view.wide]);

  useEffect(() => {
    if (isApp) return;
    hub()?.on('pageFrame', (jpeg: string) => { if (image.current) image.current.src = `data:image/jpeg;base64,${jpeg}`; });
    return () => hub()?.off?.('pageFrame');
  }, []);

  const input = (kind: string, more: object) => send('PageInput', { kind, x: 0, y: 0, delta: 0, text: '', ...more });
  const roll = (x: number, y: number, delta: number) => {
    const w = wheel.current;
    Object.assign(w, { x, y, delta: w.delta + delta });
    w.timer ||= window.setTimeout(() => { input('roda', { x: w.x, y: w.y, delta: w.delta }); w.delta = 0; w.timer = 0; }, 40);
  };
  const at = (e: React.PointerEvent | React.WheelEvent) => { const r = box.current!.getBoundingClientRect(); return { x: e.clientX - r.left, y: e.clientY - r.top }; };
  const type = (area: HTMLTextAreaElement) => { if (area.value) input('texto', { text: area.value }); area.value = ''; };

  return (
    <section className={`hud-page ${view.wide ? 'wide' : ''}`} hidden={hidden} aria-label={`Página aberta: ${view.title || host(view.url)}`}>
      <header>
        <button type="button" onClick={() => press('voltar')} aria-label="Voltar"><ArrowLeft size={17} /></button>
        <button type="button" onClick={() => press('recarregar')} aria-label="Recarregar">{view.loading ? <LoaderCircle size={17} className="hud-page-busy" /> : <RotateCw size={16} />}</button>
        <div className="hud-page-where"><strong>{host(view.url)}</strong><span>{view.title}</span></div>
        <button type="button" onClick={() => window.open(view.url, '_blank', 'noopener')} aria-label="Abrir no meu navegador"><ExternalLink size={16} /></button>
        <button type="button" onClick={() => press(view.wide ? 'diminuir' : 'aumentar')} aria-label={view.wide ? 'Diminuir' : 'Aumentar'}>{view.wide ? <Minimize2 size={16} /> : <Maximize2 size={16} />}</button>
        <button type="button" onClick={() => press('fechar')} aria-label="Fechar a página"><X size={18} /></button>
      </header>
      <div className="hud-page-body" ref={box}>
        {!isApp && <>
          <img ref={image} alt="" draggable={false} />
          {/* Um campo de verdade por cima: acentos, colar e o teclado do celular funcionam sem código próprio. */}
          <textarea
            aria-label="Conteúdo da página. Clique e digite aqui." autoComplete="off" autoCorrect="off" autoCapitalize="off" spellCheck={false}
            onPointerDown={e => { touch.current = { y: e.clientY, moved: false }; }}
            onPointerMove={e => { const t = touch.current; if (!t || e.pointerType !== 'touch' || Math.abs(e.clientY - t.y) < 6) return; t.moved = true; const p = at(e); roll(p.x, p.y, t.y - e.clientY); t.y = e.clientY; }}
            onPointerUp={e => { if (e.button === 0 && touch.current && !touch.current.moved) input('toque', at(e)); touch.current = null; }}
            onWheel={e => { const p = at(e); roll(p.x, p.y, e.deltaY); }}
            onKeyDown={e => { if (!e.nativeEvent.isComposing && !e.ctrlKey && !e.altKey && !e.metaKey && KEYS.includes(e.key)) { e.preventDefault(); input('tecla', { text: e.key }); } }}
            onInput={e => { if (!(e.nativeEvent as InputEvent).isComposing) type(e.currentTarget); }}
            onCompositionEnd={e => type(e.currentTarget)}
          />
        </>}
      </div>
    </section>
  );
};
