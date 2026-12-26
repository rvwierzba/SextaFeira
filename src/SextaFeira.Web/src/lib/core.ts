import * as signalR from '@microsoft/signalr';

/** Dentro do aplicativo Android, o cérebro está no próprio aparelho e não há servidor: a tela é a mesma, muda só este canal. */
export const isApp = navigator.userAgent.includes('SextaFeiraApp/');

/** O que a tela usa do canal com o núcleo. */
export interface Hub {
  readonly state: string;
  on(event: string, handler: (data: any) => void): void;
  off?(event: string): void;
  invoke(method: string, ...args: unknown[]): Promise<any>;
  send(method: string, ...args: unknown[]): Promise<void>;
  start(): Promise<void>;
  stop(): Promise<void>;
  onreconnecting(callback: () => void): void;
  onreconnected(callback: () => void): void;
  onclose(callback: () => void): void;
}

export const CONNECTED = signalR.HubConnectionState.Connected as string;

export const connectCore = (): Hub => isApp ? new AppHub() : new signalR.HubConnectionBuilder()
  .withUrl('/hubs/assistant')
  .withAutomaticReconnect([0, 1000, 2000, 5000, 10000, 10000, 30000])
  .configureLogging(signalR.LogLevel.Warning)
  .build();

// ── Canal do aplicativo: uma porta de mensagens que o Android entrega só a esta página ──
type Reply = { resolve: (value: any) => void; reject: (reason: Error) => void };
const waiting = new Map<number, Reply>();
const handlers = new Map<string, (data: any) => void>();
let nextId = 1;
let openPort: (port: MessagePort) => void;
const port = new Promise<MessagePort>(resolve => { openPort = resolve; });

if (isApp) {
  document.documentElement.classList.add('in-app');
  window.addEventListener('message', e => {
    if (e.data !== 'sexta' || !e.ports[0]) return;
    e.ports[0].onmessage = m => {
      const { id, event, data, error } = JSON.parse(m.data);
      if (event) { handlers.get(event)?.(data); return; }
      const reply = waiting.get(id);
      waiting.delete(id);
      if (error) reply?.reject(new Error(error)); else reply?.resolve(data);
    };
    openPort(e.ports[0]);
  });
  // Os painéis que perguntam por /api continuam iguais: aqui quem responde é o aplicativo.
  const internet = window.fetch.bind(window);
  window.fetch = async (input, init) => {
    if (typeof input !== 'string' || !input.startsWith('/api/')) return internet(input, init);
    const { status, body } = await callApp('Api', [init?.method ?? 'GET', input, typeof init?.body === 'string' ? init.body : '']);
    return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
  };
}

async function callApp(method: string, args: unknown[]): Promise<any> {
  const open = await port;
  return new Promise((resolve, reject) => {
    const id = nextId++;
    waiting.set(id, { resolve, reject });
    open.postMessage(JSON.stringify({ id, method, args }));
  });
}

class AppHub implements Hub {
  state = 'Disconnected';
  on(event: string, handler: (data: any) => void) { handlers.set(event, handler); }
  invoke(method: string, ...args: unknown[]) { return callApp(method, args); }
  async send(method: string, ...args: unknown[]) { await callApp(method, args); }
  async start() { await port; this.state = CONNECTED; }
  async stop() { this.state = 'Disconnected'; }
  onreconnecting() { /* o cérebro está no mesmo aparelho: não há conexão para cair */ }
  onreconnected() { /* idem */ }
  onclose() { /* idem */ }
}
