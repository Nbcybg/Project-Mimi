const api = globalThis.browser ?? chrome;
const stateEl = document.getElementById('state');
const detailEl = document.getElementById('detail');
const toggle = document.getElementById('toggle');
let current = false;

async function refresh() {
  try {
    const state = await api.runtime.sendMessage({ t: 'state' });
    current = Boolean(state.borrowed);
    stateEl.textContent = current ? 'Mimi is lending this browser.' : 'Not lending.';
    detailEl.textContent = state.connected ? `Connected to the PC agent (${state.browser}).` : `Not connected to the PC agent. ${state.error ?? ''}`;
    toggle.textContent = current ? 'Stop lending' : 'Lend';
    toggle.disabled = !state.connected;
  } catch (cause) {
    stateEl.textContent = 'Cannot reach the extension.';
    detailEl.textContent = String(cause && cause.message ? cause.message : cause);
  }
}

toggle.addEventListener('click', async () => {
  await api.runtime.sendMessage({ t: 'borrow', active: !current });
  await refresh();
});

refresh();
setInterval(refresh, 1000);
