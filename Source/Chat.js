// Only exact command strings leave the signed-out, read-only chat view.
(() => {
  const root = document.querySelector('yt-live-chat-item-list-renderer #items');
  const state = window.__tcView ||= {list:null, tries:0};
  const options = Array.from(document.querySelectorAll('#live-chat-view-selector-sub-menu #menu a'));
  const live = options.find(x=>/^(live|all) chat\b/i.test(x.textContent.trim()));
  const all = live && live.getAttribute('aria-selected') === 'true';
  const empty = (mode) => ({mode, batch:[], count:0});
  if (!root) return empty('loading');
  if (!all && live && state.tries++ < 6) {
    if (state.tries === 1 || state.tries === 4) {
      state.list = null;
      (live.querySelector('tp-yt-paper-item') || live).click();
    }
    return empty('switching');
  }
  const mode = all ? 'live' : 'filtered';
  const first = state.list !== root || mode !== state.mode;
  state.list = root;
  state.mode = mode;
  const batch = [];
  const items = root.querySelectorAll('yt-live-chat-text-message-renderer,yt-live-chat-paid-message-renderer');
  for (const node of items) {
    const data = node.data ?? node.__data?.data ?? node.polymerController?.data;
    const id = node.id || data?.id;
    const when = Math.floor(Number(data?.timestampUsec)/1000);
    if (first && id) { node.__tcSeenId = id; continue; }
    if (!id || !Number.isSafeInteger(when)) continue;
    if (node.__tcSeenId === id) continue;
    const textNode = node.querySelector('#message');
    if (!textNode) continue;
    const text = textNode.textContent.replace(/^[\s\u200B\u200E\u200F]+|[\s\u200B\u200E\u200F]+$/gu, '');
    if (!text) continue;
    node.__tcSeenId = id;
    if (textNode.querySelector('img, a, button')) continue;
    if (/^![a-zA-Z0-9_-]{1,32}$/.test(text) && id.length <= 256) batch.push({id, when:String(when), text});
  }
  return {mode,batch:batch.slice(-80),count:items.length};
})()
