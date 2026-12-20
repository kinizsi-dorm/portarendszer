const handlers = new Set();
const reopen = new Set();
let wasClosed = false;
let started = false;

export function onWs(fn) { handlers.add(fn); return () => handlers.delete(fn); }
export function onReconnect(fn) { reopen.add(fn); return () => reopen.delete(fn); }

function connect() {
  const proto = location.protocol === 'https:' ? 'wss' : 'ws';
  let sock;
  try { sock = new WebSocket(proto + '://' + location.host + '/ws'); } catch (e) { setTimeout(connect, 5000); return; }
  sock.onopen = () => {
    if (wasClosed) {
      wasClosed = false;
      reopen.forEach((f) => { try { f(); } catch (e) { console.error(e); } });
    }
  };
  sock.onmessage = (ev) => {
    let msg;
    try { msg = JSON.parse(ev.data); } catch (e) { return; }
    handlers.forEach((f) => { try { f(msg); } catch (e) { console.error(e); } });
  };
  sock.onclose = () => { wasClosed = true; setTimeout(connect, 5000); };
  sock.onerror = () => { try { sock.close(); } catch (e) { /* ignore */ } };
}

export function startWs() {
  if (started) return;
  started = true;
  connect();
}
