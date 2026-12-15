'use strict';
(() => {
  const player = document.getElementById('player');
  const link = new URL(decodeURIComponent(location.hash.slice(1)));
  const live = link.origin === 'https://www.bilibili.com' && link.pathname === '/blackboard/live/live-activity-player.html';
  if (!live) return;
  let showComments=link.searchParams.get('danmaku')!=='0';
  // Keep the stock toggle available. Apply the requested display state via the player API.
  link.searchParams.set('danmaku','1');
  let low=false, current=0, offered=[], restore=0, requested=0, applied=false;
  const labels=new Map();
  const qn=q=>['string','number'].includes(typeof q) && /^[1-9]\d{0,4}$/.test(String(q))? Number(q) : 0;
  function switchQuality(quality) {
    player.contentWindow.postMessage('setPlayer-'+JSON.stringify({type:'switchQuality',value:String(quality)}),link.origin);
  }
  function lower() {
    if (!low || !current || !offered.includes(current) || applied) return;
    const floor=Math.min(...offered);
    applied=true;
    if (floor<current) {
      restore=current;
      requested=floor;
      switchQuality(floor);
    }
  }
  function observe(value) {
    current=qn(value?.quality);
    const list=value?.qualityCandidates;
    if (Array.isArray(list)) {
      labels.clear();
      for (const item of list.slice(0,32)) {
        const id=qn(item?.qn);
        if (!id || labels.has(id)) continue;
        const name=typeof item.desc==='string'?item.desc.trim().slice(0,24):'';
        labels.set(id,name || ('画质 '+id));
      }
      offered=[...labels.keys()];
    }
    // A third choice while compact is a manual override, not ours to undo.
    if (restore && current && current!==restore && current!==requested) restore=0;
    lower();
    send('quality-changed');
  }
  // Only expose numeric room choices, short names and the selected state.
  // Never forward the provider's original playback event to the desktop.
  window.__biliLiveQuality=Object.freeze({
    choices:()=>offered.map(id=>[id,labels.get(id),'',id===current]),
    select(id) {
      if (!Number.isInteger(id) || !offered.includes(id)) return false;
      restore=requested=0;
      if (low) applied=true;
      if (id!==current) switchQuality(id);
      return true;
    }
  });
  const send=value=>window.chrome.webview.postMessage(value);
  // Only use the documented live-activity-player postMessage interface.
  function toggleDanmaku() {
    const value={display:showComments, opacity:100,fontScale:98,density:48,area:3,showMaskOption:false,enableMask:true};
    player.contentWindow.postMessage('setPlayer-'+JSON.stringify({type:'setDanmaku',value}),link.origin);
  }
  window.chrome.webview.addEventListener('message', message=>{
    if (message.data==='danmaku-on'||message.data==='danmaku-off') {
      showComments=message.data==='danmaku-on';
      toggleDanmaku();
    } else if (message.data==='quality-low') {
      low=true;
      lower();
    } else if (message.data==='quality-normal' && low) {
      low=applied=false;
      if (restore && offered.includes(restore)) switchQuality(restore);
      restore=requested=0;
    } else if (message.data==='exit-fullscreen' && document.fullscreenElement) {
      document.exitFullscreen().catch(()=>{});
    }
  });
  window.addEventListener('message', e=>{
    if (e.origin!==link.origin || e.source!==player.contentWindow || typeof e.data!=='string' || !e.data.startsWith('playerOperation-') || e.data.length>8192) return;
    try {
      const entry=JSON.parse(e.data.slice('playerOperation-'.length));
      if (entry.type==='playing') { observe(entry.value);if(!showComments)toggleDanmaku();send('playing'); }
      if (entry.type==='liveStateChange' && entry.value?.status===0) send('ended');
      if (entry.type==='NotAutoPlay') send('click-to-start');
    } catch {}
  });
  player.addEventListener('load',()=>send('frame-ready'));
  // Keep the provider's entire regular player (including its controls) visible
  // at small desktop sizes.
  function fit() {
    const w = document.documentElement.clientWidth, h = document.documentElement.clientHeight;
    if (!w || !h) return;
    const small = w < 640 || h < 310;
    const scale = small ? Math.min(w / 720, h / 405) : 1;
    const width = small ? 720 : w, height = small ? 405 : h;
    player.style.width=width+'px';
    player.style.height=height+'px';
    player.style.transformOrigin='top left';
    player.style.transform='translate('+Math.round((w-width*scale)/2)+'px,'+Math.round((h-height*scale)/2)+'px) scale('+scale+')';
  }
  new ResizeObserver(fit).observe(document.documentElement);
  window.addEventListener('resize',fit);
  fit();
  player.src=link.href;
})();
