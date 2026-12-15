// Offline player tests. Exercise the production bridge using an inert DOM
// and a deterministic clock. No account, media file or network is required.
const assert = require('node:assert/strict');
const test = require('node:test');
const { readFileSync } = require('node:fs');
const { join } = require('node:path');
const vm = require('node:vm');
const source = readFileSync(join(__dirname, '../../src/Bili.App/Assets/Player/controls.js'), 'utf8');

function setup({ blocked = false, loaded = true, muted = false, live = false, early = false, framesSupported = false, options = {} } = {}) {
  const log = [], timers = [], frames = [], listeners = {};
  const observers = [], videoFrames = new Map();
  function instrument(v) {
    if (framesSupported) v.requestVideoFrameCallback = cb => { videoFrames.set(v,cb); return 1; };
  }
  let time = 0;
  const rect = {left:0,top:0,width:800,height:450};
  let video = Object.assign(new EventTarget(), {
    getBoundingClientRect: () => rect,
    muted, paused: true, ended: false, volume: .42, videoWidth: 640, currentTime: 0, duration: 123.45,
    pause() { this.paused = true; this.dispatchEvent(new Event('pause')); },
    play() { this.paused = false; this.dispatchEvent(new Event('playing')); return Promise.resolve(); },
    videoHeight: 360, readyState: loaded ? 4 : 1
  });
  instrument(video);
  const container = { dataset: { screen: 'normal' }, getBoundingClientRect: () => ({left:0,top:0,width:800,height:450}) };
  let buttonReady=!early, covered=false, activeStyle=false;
  const web = { click: () => { container.dataset.screen = 'web'; } };
  const play = { click: () => log.push('play-request') };
  const dialog = { clientWidth: 600, clientHeight: 400, getClientRects: () => [1],
    getBoundingClientRect: () => ({width:600, height:400}), checkVisibility: () => true };
  let selected = 0;
  const entries = [0,16,32].map(value=>({
    dataset:{value:String(value)},classList:{contains:()=>value===selected},
    textContent:value===0?'自动(480P 标清)':value===16?'360P 流畅':'480P 标清',
    querySelector:()=>null,
    click(){ selected=value;log.push('choose:'+value); }
  }));
  const root = {
    querySelectorAll:()=>entries,
    contains: el => el?.picture === true,
    querySelector: key => ({
      'video,bwp-video': video, '.bpx-player-ctrl-web': buttonReady ? web : null,
      '.bpx-player-container': container, '.bpx-player-ctrl-play': play
    })[key] ?? null
  };
  const document = {
    hidden: false, documentElement: {},
    head: early ? {appendChild:()=>{activeStyle=true;}} : null,
    createElement:()=>({set disabled(value){activeStyle=!value;},remove(){activeStyle=false;}}),
    elementFromPoint: (x,y) => covered && y<10 ? {} : {picture:true}, getElementById: () => root,
    querySelector: key => live ? root.querySelector(key) : (blocked ? dialog : null),
    contains: root.contains,
    querySelectorAll: () => blocked ? [dialog] : [],
    addEventListener: (name, fn) => { (listeners[name] ||= []).push(fn); },
    removeEventListener: (name, fn) => { listeners[name]=(listeners[name]??[]).filter(f=>f!==fn); }
  };
  const captures = {};
  const window = {
    chrome: { webview: { postMessage: m => log.push(m) } },
    addEventListener: (name, fn, options) => {
      if (options === true || options?.capture) (captures[name] ??= new Set()).add(fn);
    },
    removeEventListener: (name, fn) => captures[name]?.delete(fn)
  };
  vm.runInNewContext(source, {
    window, document, innerWidth:800, innerHeight:450,
    performance:{now:()=>time}, requestAnimationFrame: fn=>{ frames.push(fn); return frames.length; },
    location: new URL(live ?
      'https://www.bilibili.com/blackboard/live/live-activity-player.html' : 'https://www.bilibili.com/video/BV1xx411c7mD/'),
    getComputedStyle: () => ({ display:'block', visibility:'visible', opacity:'1' }),
    MutationObserver: class {
      constructor(cb) { this.cb=cb; observers.push(this); }
      observe(target) { this.target=target; }
      disconnect() { this.target=null; }
    },
    setTimeout: fn => { timers.push(fn); return fn; },
    clearTimeout: fn => { const i=timers.indexOf(fn); if(i>=0) timers.splice(i,1); },
    __LIVE__: live, __MUTED__: muted, __COMMENTS__: false, __OPTIONS__: options
  });
  return { video, log, rect, container, frame:(ms=17)=>{ time+=ms; for(const fn of frames.splice(0))fn(time); },
    pendingFrames:()=>frames.length,
    presentFrame:v=>videoFrames.get(v)?.(),
    mutatePlayer:()=>{ for(const o of observers) if (o.target===root) o.cb([]); },
    cover:on=>{covered=on;}, hasLayout:()=>activeStyle,
    enableButton:()=>{buttonReady=true;for(const fn of listeners.loadedmetadata) fn({target:video});}, showDialog:()=>{ blocked=true; }, hideDialog:()=>{ blocked=false; },
    controls: window.__biliDesktop, document,
    replace: () => {
      video = Object.assign(new EventTarget(), {muted:false, paused:true, volume:1, getBoundingClientRect:()=>rect,
        videoWidth:1280, videoHeight:720, readyState:4, currentTime:8, duration:110});
      instrument(video);
      for (const fn of listeners.loadedmetadata) fn({target:video});
      video.paused = false;
      video.dispatchEvent(new Event('playing'));
      return video;
    },
    advance: () => { for (const task of timers.splice(0)) task(); },
    fire: (kind, data={}) => {
      const e = {isTrusted:true, target:video, button:0, clientX:200, clientY:100, detail:1,
        preventDefault() { this.prevented=true; }, stopImmediatePropagation() {}, ...data};
      for (const fn of captures[kind] ?? []) fn(e);
      if (!e.intercepted) for (const fn of listeners[kind] ?? []) fn(e);
      return e;
    },
    emit: kind => video.dispatchEvent(new Event(kind)) };
}

test('detached players cannot advance a queue or seek the replacement by mistake',()=>{
  const s=setup();
  s.video.play();s.frame();s.frame();
  const old=s.video,fresh=s.replace(),before=s.log.length;
  old.currentTime=old.duration;old.ended=true;
  for(const kind of ['ended','timeupdate','durationchange','pause','volumechange'])old.dispatchEvent(new Event(kind));
  assert.equal(s.log.length,before);
  assert.equal(s.controls.seek(44,1),false);
  assert.equal(fresh.currentTime,8);
  assert.equal(s.controls.seek(32,2),true);
  assert.equal(fresh.currentTime,32);
  assert.deepEqual(s.log.filter(m=>m.startsWith('media:')),['media:1','media:2']);
});

test('the desktop learns when a site prompt opens and closes, once per change',()=>{
  const s=setup();
  s.showDialog();
  s.controls.playPause();s.controls.playPause();
  s.hideDialog();s.controls.seek(8);
  assert.deepEqual(s.log.filter(m=>m.startsWith('prompt-')),['prompt-open','prompt-closed']);
});

test('muting leaves the nonzero level intact and unmuting from zero restores it', () => {
  const s = setup();
  s.video.paused = false;
  s.emit('playing');
  assert.equal(s.controls.toggle(), true);
  assert.equal(s.video.muted, true);
  assert.equal(s.video.volume, .42);
  s.video.volume = 0;
  s.emit('volumechange');
  assert.equal(s.controls.toggle(), true);
  assert.equal(s.video.muted, false);
  assert.equal(s.video.volume, .42);
  assert.deepEqual(s.log.filter(x => x.startsWith('sound-')), ['sound-on','sound-off','sound-on']);
});

test('desktop live controls can hide the duplicate bar and restore the site toolbar',()=>{
  const s=setup({live:true,early:true});
  s.controls.bar(true);
  assert.equal(s.hasLayout(),true);
  s.controls.bar(false);
  assert.equal(s.hasLayout(),false);
});

test('releasing a temporary hold returns to the saved rate even if a prompt just opened',()=>{
  const s=setup();
  assert.equal(s.controls.speed(1.25),true);
  assert.equal(s.controls.speed(2,true),true);
  s.showDialog();
  assert.equal(s.controls.speed(3,true),false);
  assert.equal(s.controls.speed(1.25,true),true);
  assert.equal(s.video.playbackRate,1.25);
});

test('the first picture click cannot reach a provider that schedules a late pause on double click', () => {
  const s=setup();
  s.video.play();
  s.fire('pointerdown');
  const first=s.fire('click');
  s.fire('pointerdown');
  const second=s.fire('click',{detail:2});
  s.fire('dblclick',{detail:2});
  s.advance();
  if (!first.prevented || !second.prevented) s.video.pause();
  assert.equal(s.video.paused,false);
  assert.equal(s.log.filter(x=>x==='toggle-fullscreen').length,1);
  const control={closest:key=>key.includes('button')?{}:null};
  s.fire('pointerdown',{target:control});
  assert.ok(!s.fire('click',{target:control}).prevented);
  s.showDialog();
  s.fire('pointerdown');
  assert.ok(!s.fire('click').prevented);
});

test('a slow player is started only once after it can play', () => {
  const s = setup({loaded:false});
  s.advance();
  assert.ok(!s.log.includes('play-request'));
  s.video.readyState = 4;
  s.emit('canplay');
  s.advance();
  s.emit('canplay');
  s.advance();
  assert.equal(s.log.filter(x => x === 'play-request').length, 1);
});

test('a quality replacement carries the last volume and mute state to the new element', () => {
  const s = setup();
  s.emit('playing');
  s.controls.toggle();
  const next = s.replace();
  assert.equal(next.muted, true);
  s.controls.toggle();
  assert.equal(next.muted, false);
  assert.equal(next.volume, .42);
});

test('a user pause, prior playback or visible site prompt prevents automatic play', () => {
  const paused = setup();
  paused.fire('pointerdown');
  const played = setup();
  played.emit('playing');
  const blocked = setup({blocked:true});
  for (const item of [paused, played, blocked]) {
    item.advance();
    assert.ok(!item.log.includes('play-request'));
  }
  assert.ok(blocked.log.includes('site-prompt'));
});

test('a video click toggles once even with or without site handling', () => {
  const s=setup();
  s.video.play();
  s.fire('pointerdown'); s.fire('click'); s.advance();
  assert.equal(s.video.paused,true);
  s.fire('pointerdown'); s.fire('click'); s.video.play(); s.advance();
  assert.equal(s.video.paused,false);
  s.fire('pointerdown'); s.fire('click'); s.video.pause(); s.advance();
  assert.equal(s.video.paused,true);
});

test('drag, double click, links and visible dialogs cannot trigger extra playback', () => {
  const s=setup();
  const unrelated={closest:()=>null};
  s.fire('pointerdown'); s.fire('click',{clientX:330}); s.advance();
  assert.equal(s.video.paused,true);
  s.fire('pointerdown'); s.fire('click'); s.fire('click',{detail:2}); s.advance();
  assert.equal(s.video.paused,true);
  s.fire('pointerdown',{target:unrelated}); s.fire('click',{target:unrelated}); s.advance();
  assert.equal(s.video.paused,true);
  const dialog=setup({blocked:true});
  dialog.fire('pointerdown'); dialog.fire('click'); dialog.advance();
  assert.equal(dialog.video.paused,true);
});

test('wheel controls the player within bounds and leaves modified scrolling alone', () => {
  const s=setup();
  s.video.play();
  assert.ok(s.fire('wheel',{deltaY:-100}).prevented);
  assert.equal(s.video.volume,.47);
  assert.ok(s.fire('wheel',{deltaY:100}).prevented);
  assert.equal(s.video.volume,.42);
  assert.ok(!s.fire('wheel',{deltaY:-100,ctrlKey:true}).prevented);
  assert.ok(!s.fire('wheel',{deltaY:100,target:{closest:()=>null}}).prevented);
  assert.equal(s.video.volume,.42);
  s.video.volume=.03;
  s.fire('wheel',{deltaY:100});
  assert.equal(s.video.volume,0);
  s.fire('wheel',{deltaY:-100});
  assert.equal(s.video.volume,.05);
  assert.equal(s.video.muted,false);
  s.video.volume=.99;
  s.fire('wheel',{deltaY:-100});
  assert.equal(s.video.volume,1);
});

test('slider can set, mute or restore the active media and publish the exact level', () => {
  const s=setup({muted:true});
  s.video.play();
  assert.equal(s.controls.setVolume(64),true);
  assert.equal(s.video.volume,.64);
  assert.equal(s.video.muted,false);
  assert.ok(s.log.includes('level:64'));
  s.controls.setVolume(0);
  assert.ok(s.log.includes('level:0'));
  s.controls.toggle();
  assert.equal(s.video.volume,.64);
  assert.equal(s.controls.setVolume(NaN),false);
  assert.equal(s.controls.setVolume(101),false);
  assert.equal(s.controls.playPause(),true);
  assert.equal(s.video.paused,true);
});

test('live player handles direct clicks, overlay clicks and wheel on the picture only', () => {
  const s=setup({live:true});
  s.video.play();
  const overlay={closest: selector=>selector.includes('video-area') ? {picture:true} : null};
  const control={closest: selector=>selector.includes('[role=slider]') ? {} : null};
  s.fire('pointerdown',{target:overlay});
  s.fire('click',{target:overlay});
  s.advance();
  assert.equal(s.video.paused,true);
  s.fire('pointerdown',{target:control});
  s.fire('click',{target:control});
  s.advance();
  assert.equal(s.video.paused,true);
  s.fire('pointerdown');
  s.fire('click');
  s.advance();
  assert.equal(s.video.paused,false);
  assert.ok(s.fire('wheel',{target:overlay,deltaY:100}).prevented);
  assert.equal(s.video.volume,.37);
  assert.ok(!s.fire('wheel',{target:control,deltaY:-100}).prevented);
  assert.equal(s.video.volume,.37);
  assert.ok(!s.log.includes('play-request'));
});

test('cancelled, right-button and untrusted clicks do not pause a playing video', () => {
  const s=setup();
  s.video.play();
  s.fire('pointerdown');
  s.fire('pointercancel');
  s.fire('click');
  s.advance();
  assert.equal(s.video.paused,false);
  for (const options of [{button:2}, {isTrusted:false}]) {
    s.fire('pointerdown',options);
    s.fire('click',options);
    s.advance();
    assert.equal(s.video.paused,false);
  }
  s.fire('pointerdown');
  s.fire('click');
  const next=s.replace();
  s.advance();
  assert.equal(next.paused,false);
});

test('precision, horizontal and modifier wheel input preserves page interactions', () => {
  const s=setup();
  s.video.play();
  for (const opts of [{shiftKey:true}, {metaKey:true}, {altKey:true}, {deltaX:200}, {isTrusted:false}]) {
    assert.ok(!s.fire('wheel',{deltaY:10,...opts}).prevented);
  }
  assert.equal(s.video.volume,.42);
  s.fire('wheel',{deltaY:-4,deltaMode:0});
  assert.equal(s.video.volume,.43);
  s.fire('wheel',{deltaY:1,deltaMode:1});
  assert.equal(s.video.volume,.38);
  const dialog=setup({blocked:true});
  assert.ok(!dialog.fire('wheel',{deltaY:100}).prevented);
  assert.equal(dialog.video.volume,.42);
});

test('a decoded frame behind the ordinary page cannot reveal that page', () => {
  const s=setup();
  Object.assign(s.rect,{left:16,top:168,width:668,height:376});
  s.video.play();
  for(let i=0;i<5;i++)s.frame();
  assert.equal(s.log.includes('media-ready'),false);
  Object.assign(s.rect,{left:0,top:0,width:800,height:450});
  s.frame();
  assert.equal(s.log.includes('media-ready'),false);
  s.frame();s.frame();
  assert.equal(s.log.filter(x=>x==='media-ready').length,1);
});

test('a transient fit or a replaced player cannot satisfy the frame check', () => {
  const s=setup();
  s.frame();
  s.rect.top=168;
  s.frame();
  s.rect.top=0;
  s.frame();
  const next=s.replace();
  s.frame();
  assert.equal(s.log.includes('media-ready'),false);
  s.frame();s.frame();
  next.dispatchEvent(new Event('playing'));
  assert.equal(s.log.filter(x=>x==='media-ready').length,1);
});

test('metadata alone stays behind the loading panel, while live keeps its own startup', () => {
  const s=setup({loaded:false});
  s.frame();s.frame();s.frame();
  assert.equal(s.log.includes('media-ready'),false);
  s.video.readyState=3;
  s.emit('canplay');s.frame();s.frame();s.frame();
  assert.ok(s.log.includes('media-ready'));
  const live=setup({live:true});
  assert.ok(live.log.includes('media-ready'));
});

test('an autoplaying clip cannot silently advance under the native loading panel', () => {
  const s=setup();
  Object.assign(s.rect,{left:16,top:168,width:668,height:376});
  s.video.play();
  assert.equal(s.video.paused,true);
  Object.assign(s.rect,{left:0,top:0,width:800,height:450});
  s.frame();s.frame();s.frame();
  assert.equal(s.video.paused,true);
  s.controls.present();
  assert.equal(s.video.paused,false);
  s.video.pause();
  s.controls.present();
  assert.equal(s.video.paused,true);
});

test('showing the player does not resume a user pause or an initially paused video', () => {
  const s=setup();
  s.frame();s.frame();s.frame();
  s.controls.present();
  assert.equal(s.video.paused,true);
  const b=setup();
  b.rect.top=168;
  b.video.play();
  b.fire('keydown');
  b.rect.top=0;
  b.frame();b.frame();b.frame();
  b.controls.present();
  assert.equal(b.video.paused,true);
});

test('an already full player with a centered portrait video may keep its black bars', () => {
  const s=setup();
  Object.assign(s.rect,{left:275,top:0,width:250,height:450});
  s.frame();s.frame();s.frame();
  assert.ok(s.log.includes('media-ready'));
});

test('an offset picture or ordinary page cannot pass as a centered full-screen player', () => {
  const s=setup();
  Object.assign(s.rect,{left:80,top:0,width:250,height:450});
  s.frame();s.frame();
  s.rect.left=275;
  s.container.dataset.screen='normal';
  s.frame();s.frame();
  assert.ok(!s.log.includes('media-ready'));
  s.container.dataset.screen='web';
  s.frame();s.frame();
  assert.ok(s.log.includes('media-ready'));
  assert.equal(s.pendingFrames(),0);
});

test('first-frame measures a real compositor callback once, ignoring a replaced player', () => {
  const s=setup({framesSupported:true});
  s.frame();s.frame();
  assert.ok(s.log.includes('media-ready'));
  const next=s.replace();
  s.presentFrame(s.video);
  assert.ok(!s.log.includes('first-frame'));
  s.presentFrame(next);s.presentFrame(next);
  assert.equal(s.log.filter(x=>x==='first-frame').length,1);
  const fallback=setup();
  fallback.frame();fallback.frame();fallback.video.play();fallback.emit('timeupdate');
  assert.ok(!fallback.log.includes('first-frame'));
});

test('a submitted frame wakes layout before the provider sends loadeddata or canplay', () => {
  const s=setup({loaded:false,framesSupported:true});
  s.frame();
  s.video.readyState=2;
  s.presentFrame(s.video);
  s.frame();
  assert.ok(!s.log.includes('media-ready'));
  s.frame();
  assert.equal(s.log.filter(x=>x==='media-ready').length,1);
  s.emit('canplay');s.frame();s.frame();
  assert.equal(s.log.filter(x=>x==='media-ready').length,1);
});

test('a real video frame can be shown while the audio track still holds readyState at metadata', () => {
  const s=setup({loaded:false,framesSupported:true});
  s.presentFrame(s.video);
  s.frame();
  assert.ok(!s.log.includes('media-ready'));
  s.frame();
  assert.ok(s.log.includes('media-ready'));
  assert.ok(!s.log.includes('watching'));
  assert.ok(!s.log.includes('play-request'));
});

test('an early frame never loses the initial play request once the remaining data arrives', () => {
  const s=setup({loaded:false,framesSupported:true});
  s.presentFrame(s.video);
  s.frame();s.frame();
  s.video.readyState=3;
  s.emit('canplay');
  s.frame();s.frame();
  assert.equal(s.log.filter(m=>m==='play-request').length,1);
  s.emit('loadeddata');
  s.emit('canplay');
  assert.equal(s.log.filter(m=>m==='play-request').length,1);
});

test('a seek or a new source invalidates an early frame before it can be revealed', () => {
  for (const event of ['seeking','emptied']) {
    const s=setup({loaded:false,framesSupported:true});
    s.presentFrame(s.video);
    s.frame();
    s.emit(event);
    s.frame();
    assert.ok(!s.log.includes('media-ready'));
    s.video.readyState=3;
    s.emit('canplay');
    s.frame();
    assert.ok(!s.log.includes('media-ready'));
    s.frame();
    assert.ok(s.log.includes('media-ready'));
  }
});

test('a media clock with data wakes layout even without frame callback support', () => {
  const s=setup({loaded:false});
  s.frame();
  s.emit('timeupdate');
  assert.equal(s.pendingFrames(),0);
  s.video.readyState=2;
  s.emit('timeupdate');
  s.frame();s.frame();
  assert.ok(s.log.includes('media-ready'));
  assert.ok(!s.log.includes('first-frame'));
});

test('layout handoff does no forced measurements before the picture is decoded', () => {
  const s=setup({loaded:false,early:true});
  let reads=0;
  s.video.getBoundingClientRect=()=>{
    reads++;
    return s.hasLayout()?s.rect:{left:16,top:168,width:668,height:422};
  };
  s.enableButton();
  for(let i=0;i<120;i++) s.frame();
  assert.equal(reads,0);
  assert.equal(s.pendingFrames(),0);
  assert.ok(s.hasLayout());
  s.video.getBoundingClientRect=()=>s.rect;
  s.video.readyState=2;
  s.emit('loadeddata');
  for(let i=0;i<5;i++) s.frame();
  assert.ok(s.log.includes('media-ready'));
  assert.ok(!s.hasLayout());
});

test('startup sleeps before media data and coalesces player mutations in one paint', () => {
  const s=setup({loaded:false});
  s.frame();
  assert.equal(s.pendingFrames(),0);
  for(let i=0;i<20;i++)s.mutatePlayer();
  assert.equal(s.pendingFrames(),1);
  s.frame();
  assert.equal(s.pendingFrames(),0);
  s.video.readyState=3;
  s.emit('loadeddata');
  s.frame();s.frame();
  assert.ok(s.log.includes('media-ready'));
});

test('a stalled layout stops scheduling paints after the startup deadline', () => {
  const s=setup();
  s.rect.top=168;
  s.frame();
  assert.equal(s.pendingFrames(),1);
  s.frame(22001);
  assert.equal(s.pendingFrames(),0);
  assert.ok(!s.log.includes('media-ready'));
});

test('a site prompt appearing while the picture is hidden prevents automatic resume', () => {
  const s=setup();
  s.rect.top=168;
  s.video.play();
  assert.equal(s.video.paused,true);
  s.showDialog();
  s.rect.top=0;
  s.frame();s.frame();
  s.controls.present();
  assert.equal(s.video.paused,true);
});

test('a quick return to automatic is applied once after the picture changes', () => {
  const s=setup();
  s.controls.selectQuality(16);
  s.controls.selectQuality(0);
  assert.deepEqual(s.log.filter(x=>x.startsWith('choose:')),['choose:16']);
  s.emit('resize');s.emit('resize');
  assert.deepEqual(s.log.filter(x=>x.startsWith('choose:')),['choose:16']);
  s.advance();
  assert.deepEqual(s.log.filter(x=>x.startsWith('choose:')),['choose:16','choose:0']);
});

test('a later explicit quality choice cancels a deferred automatic switch', () => {
  const s=setup();
  s.controls.selectQuality(16);
  s.controls.selectQuality(0);
  s.emit('resize');
  s.controls.selectQuality(32);
  s.advance();
  assert.deepEqual(s.log.filter(x=>x.startsWith('choose:')),['choose:16','choose:32']);
});

test('queued quality requests stop on a prompt, a site choice or a new video', () => {
  for(const cancel of [s=>s.showDialog(),s=>s.replace(),
    s=>s.fire('click',{target:{closest:()=>({})}})]) {
    const s=setup();
    s.controls.selectQuality(16);
    assert.equal(s.controls.selectQuality(0),'queued');
    cancel(s);
    s.emit('resize');
    s.advance();
    assert.deepEqual(s.log.filter(x=>x.startsWith('choose:')),['choose:16']);
  }
});

test('a missing resize event permits one bounded fallback for an explicit auto choice', () => {
  const s=setup();
  s.controls.selectQuality(16);
  s.controls.selectQuality(0);
  s.advance();
  s.emit('resize');
  s.advance();
  assert.deepEqual(s.log.filter(x=>x.startsWith('choose:')),['choose:16','choose:0']);
});

test('a buffering video keeps its timeline and accepts a new target while metadata is valid', () => {
  const s=setup();
  s.frame();s.frame();
  s.video.readyState=1;
  s.video.currentTime=32;
  s.emit('timeupdate');
  assert.equal(s.log.at(-1),'timeline:32000:123450:0');
  assert.equal(s.controls.seek(14),true);
  assert.equal(s.video.currentTime,14);
  s.video.duration=NaN;
  s.emit('emptied');
  assert.equal(s.log.at(-1),'timeline:0:0:0');
  assert.equal(s.controls.seek(55),false);
});

test('fullscreen timeline follows lower picture movement only while fullscreen and avoids prompts', () => {
  const s=setup();
  const count=()=>s.log.filter(x=>x==='show-timeline').length;
  const move=()=>s.fire('pointermove',{clientY:370});
  move();
  assert.equal(count(),0);
  s.controls.screenMode(true);
  s.fire('pointermove',{clientY:18});
  s.fire('pointermove',{clientY:370,isTrusted:false});
  assert.equal(count(),0);
  move();move();
  assert.equal(count(),1);
  s.controls.screenMode(false);
  s.frame(400);move();
  assert.equal(count(),1);
  s.controls.screenMode(true);s.showDialog();
  move();
  assert.equal(count(),1);
});

test('timeline follows media duration, time, seeking, ending and a replacement video', () => {
  const s=setup();
  const timeline=()=>s.log.filter(x=>x.startsWith('timeline:'));
  assert.deepEqual(timeline(),['timeline:0:123450:0']);
  s.video.currentTime=15.5;
  s.emit('timeupdate');s.emit('timeupdate');
  assert.equal(timeline().length,2);
  assert.equal(timeline().at(-1),'timeline:15500:123450:0');
  s.video.duration=90;
  s.emit('durationchange');
  assert.equal(timeline().at(-1),'timeline:15500:90000:0');
  s.video.currentTime=90;
  s.emit('ended');
  assert.equal(timeline().at(-1),'timeline:90000:90000:0');
  const next=s.replace();
  s.video.currentTime=33;
  s.emit('timeupdate');
  assert.equal(timeline().at(-1),'timeline:8000:110000:0');
  assert.equal(s.controls.seek(20.05),true);
  assert.equal(next.currentTime,20.05);
  assert.equal(s.video.currentTime,33);
});

test('desktop seeking clamps the position without changing playback state', () => {
  const s=setup();
  assert.equal(s.controls.seek(45.25),true);
  assert.equal(s.video.currentTime,45.25);
  assert.equal(s.video.paused,true);
  s.video.play();
  assert.equal(s.controls.seek(-1),true);
  assert.equal(s.video.currentTime,0);
  assert.equal(s.controls.seek(150),true);
  assert.equal(s.video.currentTime,s.video.duration);
  assert.equal(s.video.paused,false);
  for(const value of [null,'7',NaN,Infinity]) assert.equal(s.controls.seek(value),false);
});

test('no fictitious timeline or seeking for live or unavailable media, no jumps under a prompt', () => {
  for(const config of [{live:true},{loaded:false}]) {
    const s=setup(config);
    if (!config.live) { s.video.duration=Infinity; s.emit('durationchange'); }
    assert.equal(s.controls.seek(50),false);
    assert.equal(s.video.currentTime,0);
    assert.ok(!s.log.some(x=>x.startsWith('timeline:') && x!=='timeline:0:0:0'));
  }
  const blocked=setup({blocked:true});
  assert.equal(blocked.controls.seek(20),false);
  assert.equal(blocked.video.currentTime,0);
});

test('one trusted picture double click requests one desktop fullscreen change without pausing', () => {
  for(const live of [false,true]) {
    const s=setup({live});
    s.video.play();
    s.fire('pointerdown');s.fire('click');
    s.fire('pointerdown');s.fire('click',{detail:2});
    const dbl=s.fire('dblclick',{detail:2});
    s.advance();
    assert.ok(dbl.prevented);
    assert.equal(s.video.paused,false);
    assert.equal(s.log.filter(x=>x==='toggle-fullscreen').length,1);
  }
});

test('fullscreen gestures ignore controls, dialogs, other buttons and script-generated clicks', () => {
  const s=setup();
  for(const options of [{isTrusted:false},{button:2},{target:{closest:()=>null}},{ctrlKey:true}])
    assert.ok(!s.fire('dblclick',options).prevented);
  s.showDialog();
  s.fire('dblclick');
  assert.ok(!s.log.includes('toggle-fullscreen'));
});

test('the decoded picture can fill the frame before the delayed web button arrives', () => {
  const s=setup({early:true});
  s.frame();s.frame();
  assert.ok(s.hasLayout());
  assert.ok(s.log.includes('media-ready'));
  s.enableButton();
  s.frame();s.frame();
  assert.equal(s.container.dataset.screen,'web');
  assert.equal(s.hasLayout(),false);
  assert.equal(s.log.filter(x=>x==='media-ready').length,1);
});

test('handoff waits until the real site layout fills the frame even if web mode is already reported', () => {
  const s=setup({early:true});
  const site={left:16,top:168,width:668,height:422};
  s.video.getBoundingClientRect=()=>s.hasLayout()?s.rect:site;
  s.frame();s.frame();
  assert.ok(s.log.includes('media-ready'));
  s.enableButton();
  assert.equal(s.container.dataset.screen,'web');
  s.frame();s.frame();
  assert.equal(s.hasLayout(),true);
  Object.assign(site,s.rect);
  s.cover(true);
  s.frame();s.frame();
  assert.equal(s.hasLayout(),true);
  s.cover(false);
  s.frame();
  assert.equal(s.hasLayout(),true);
  s.frame();
  assert.equal(s.hasLayout(),false);
  assert.equal(s.pendingFrames(),0);
});

test('a layout that never catches up is guarded without perpetual paint checks', () => {
  const s=setup({early:true});
  s.frame();s.frame();s.enableButton();
  s.cover(true);
  s.frame(22001);
  assert.equal(s.hasLayout(),true);
  assert.equal(s.pendingFrames(),0);
});

test('the fast path rejects an overlapping site header and visible dialogs', () => {
  const s=setup({early:true});
  s.cover(true);
  s.frame();s.frame();s.frame();
  assert.ok(!s.log.includes('media-ready'));
  s.cover(false);s.frame();s.frame();
  assert.ok(s.log.includes('media-ready'));
  const blocked=setup({early:true,blocked:true});
  blocked.frame();blocked.frame();
  assert.ok(!blocked.log.includes('media-ready'));
  blocked.enableButton();
  blocked.frame();blocked.frame();blocked.frame();
  assert.ok(blocked.log.includes('media-ready'));
});

test('restore speed and nonzero volume on attach and after a quality replacement without unmuting', () => {
  const s=setup({muted:true,options:{volume:63,speed:1.5}});
  assert.equal(s.video.volume,.63);
  assert.equal(s.video.muted,true);
  assert.equal(s.video.playbackRate,1.5);
  const replacement=s.replace();
  assert.equal(replacement.volume,.63);
  assert.equal(replacement.playbackRate,1.5);
  assert.equal(replacement.muted,true);
});

test('temporary speed can be restored, rejects out of range values and never speeds up live', () => {
  const s=setup();
  for(const value of [null,NaN,'2',.01,5]) assert.equal(s.controls.speed(value),false);
  assert.equal(s.controls.speed(1.25),true);
  assert.equal(s.controls.speed(2,true),true);
  assert.equal(s.video.playbackRate,2);
  assert.equal(s.controls.speed(1.25),true);
  const replacement=s.replace();
  assert.equal(replacement.playbackRate,1.25);
  assert.equal(setup({live:true}).controls.speed(2),false);
  assert.equal(setup({blocked:true}).controls.speed(2),false);
});

test('buffer reports only the range containing the clock, clears on seek and ignores stale elements', () => {
  const s=setup(), received=()=>s.log.filter(x=>x.startsWith('timeline:')).map(x=>'buffer:'+x.split(':')[3]);
  s.video.buffered={length:2,start:i=>[0,30][i],end:i=>[12,100][i]};
  s.emit('progress');s.emit('progress');
  assert.equal(received().at(-1),'buffer:12000');
  assert.equal(received().filter(x=>x==='buffer:12000').length,1);
  s.controls.seek(22);
  assert.equal(received().at(-1),'buffer:0');
  s.controls.seek(50);
  assert.equal(received().at(-1),'buffer:100000');
  s.replace();
  assert.equal(received().at(-1),'buffer:0');
  const n=received().length;
  s.emit('progress');
  assert.equal(received().length,n);
  const live=setup({live:true});
  live.emit('progress');
  assert.ok(!live.log.some(x=>x.startsWith('buffer:') || x.startsWith('timeline:')));
});

test('collapsed timeline combines buffer and clock once per media second without losing viewing events', () => {
  const s=setup();
  s.video.play();s.frame();s.frame();
  s.controls.reduceClock(true,1);
  const times=()=>s.log.filter(x=>x.startsWith('timeline:'));
  const before=times().length;
  s.video.buffered={length:1,start:()=>0,end:()=>s.video.currentTime+5};
  for(let i=1;i<=29;i++) {
    s.video.currentTime=i/10;
    s.emit('timeupdate');s.emit('progress');
  }
  assert.equal(s.log.filter(x=>x==='watching').length,1);
  assert.equal(s.log.some(x=>x.startsWith('buffer:')),false);
  assert.deepEqual(times().slice(before),['timeline:1000:123450:6000','timeline:2000:123450:7000']);
  s.controls.reduceClock(false,1);
  assert.equal(times().at(-1),'timeline:2900:123450:7900');
  s.video.currentTime=2.921;s.emit('timeupdate');
  assert.equal(times().at(-1),'timeline:2921:123450:7921');
});

test('compact clock immediately synchronizes pause, seek, replacement, and completion', () => {
  const s=setup();
  s.video.play();s.frame();s.frame();
  s.controls.reduceClock(true,1);
  const times=()=>s.log.filter(x=>x.startsWith('timeline:'));
  s.video.currentTime=.731;
  s.emit('timeupdate');
  s.video.pause();
  assert.equal(times().at(-1),'timeline:731:123450:0');
  s.video.play();
  s.controls.seek(0.811);
  assert.equal(times().at(-1),'timeline:811:123450:0');
  s.video.currentTime=.975;
  s.emit('seeked');
  assert.equal(times().at(-1),'timeline:975:123450:0');
  const next=s.replace();
  assert.equal(times().at(-1),'timeline:8000:110000:0');
  s.controls.reduceClock(false,1);
  next.currentTime=8.6;s.emit('timeupdate');
  assert.equal(times().at(-1),'timeline:8000:110000:0');
  next.currentTime=next.duration;next.ended=true;
  s.emit('ended');s.emit('ended');
  assert.equal(times().at(-1),'timeline:110000:110000:0');
  assert.equal(s.log.filter(x=>x==='part-ended').length,1);
});

test('completion requires genuine end position, no visible prompt and sends only once', () => {
  const s=setup();
  s.video.play();s.frame();s.frame();
  s.emit('ended');assert.ok(!s.log.includes('part-ended'));
  s.video.currentTime=s.video.duration;s.video.ended=true;
  s.emit('ended');s.emit('ended');
  assert.equal(s.log.filter(x=>x==='part-ended').length,1);
  for(const cfg of [{live:true},{blocked:true}]) {
    const other=setup(cfg);
    other.video.play();other.frame();other.frame();
    other.video.ended=true;other.video.currentTime=other.video.duration;
    other.emit('ended');
    assert.ok(!other.log.includes('part-ended'));
  }
});

test('exposed motion is distinct from metadata, pause, seek and a hidden automatic start', () => {
  const s=setup();
  s.emit('timeupdate');s.controls.seek(9);s.emit('timeupdate');
  assert.ok(!s.log.includes('watching'));
  s.video.play();s.emit('timeupdate');
  assert.ok(!s.log.includes('watching'));
  s.frame();s.frame();
  s.video.currentTime=10;s.emit('timeupdate');s.emit('timeupdate');
  assert.equal(s.log.filter(x=>x==='watching').length,1);
});

test('optional double click edges seek ten seconds without also toggling fullscreen or pause', () => {
  const s=setup({options:{edges:true}});
  s.video.play();s.video.currentTime=50;
  s.fire('dblclick',{clientX:70});assert.equal(s.video.currentTime,40);
  s.fire('dblclick',{clientX:790});assert.equal(s.video.currentTime,50);
  assert.ok(!s.log.includes('toggle-fullscreen') && !s.video.paused);
  s.fire('dblclick',{clientX:400});assert.ok(s.log.includes('toggle-fullscreen'));
  const live=setup({live:true,options:{edges:true}});
  live.fire('dblclick',{clientX:12});assert.ok(live.log.includes('toggle-fullscreen'));
});

test('window capture wakes on intercepted pointer movement and on mouse-only events without duplicate messages', () => {
  for (const live of [false, true]) {
    const s = setup({live});
    const count = () => s.log.filter(m => m === 'show-timeline').length;
    s.controls.bar(true);
    s.fire('pointermove', {intercepted:true});
    assert.equal(count(), 1);
    s.fire('mousemove');
    assert.equal(count(), 1);
    s.frame(2600);
    s.fire('mousemove', {intercepted:true});
    assert.equal(count(), 2);
    s.controls.bar(false);
    s.frame(2600);
    s.fire('mousemove');
    s.fire('pointermove');
    assert.equal(count(), 2);
  }
});

test('movement cannot wake a hidden document, a site prompt or a disabled bar', () => {
  const s = setup();
  const count = () => s.log.filter(m => m === 'show-timeline').length;
  s.controls.bar(true);
  s.document.hidden = true;
  s.fire('pointermove');
  s.fire('mousemove');
  s.document.hidden = false;
  s.showDialog();
  s.fire('mousemove');
  s.hideDialog();
  s.fire('mousemove', {isTrusted:false});
  assert.equal(count(), 0);
  s.fire('mousemove');
  assert.equal(count(), 1);
  s.controls.bar(false);
  s.controls.bar(true);
  s.fire('mousemove');
  assert.equal(count(), 2);
});

test('native bar can wake in a normal window as well as full screen, respecting dialogs and throttling', () => {
  const s=setup(), move=()=>s.fire('pointermove',{clientY:80});
  s.controls.bar(true);move();move();
  assert.equal(s.log.filter(x=>x==='show-timeline').length,1);
  s.frame(500);s.showDialog();move();
  s.controls.bar(false);move();
  assert.equal(s.log.filter(x=>x==='show-timeline').length,1);
});

test('prompts prevent quality automation and comment controls when unavailable', () => {
  const s=setup({blocked:true});
  assert.equal(s.controls.selectQuality(16),false);
  assert.equal(s.controls.danmaku(true),false);
  assert.ok(!s.log.includes('choose:16'));
});
test('a fitted paused player requests play without waiting for the fallback timer',()=>{
  const s=setup(); s.frame(); s.frame();
  assert.equal(s.log.filter(x=>x==='play-request').length,1);
  s.advance();
  assert.equal(s.log.filter(x=>x==='play-request').length,1);
});
test('persistent buffering is reported once and ends on recovery, never for pause or prompts',()=>{
  const s=setup(); s.video.play(); s.frame(); s.frame();
  s.emit('waiting');s.emit('waiting');s.advance();
  assert.equal(s.log.filter(x=>x==='buffering').length,1);
  s.emit('playing');s.advance();
  assert.ok(s.log.includes('buffered'));
  s.emit('waiting');s.video.pause();s.advance();
  s.video.play();s.emit('waiting');s.showDialog();s.advance();
  assert.equal(s.log.filter(x=>x==='buffering').length,1);
});
test('advancing playback clears buffering even without a second playing event',()=>{
  const s=setup(); s.video.play();s.frame();s.frame();s.emit('waiting');s.advance();
  s.video.currentTime = 2;s.emit('timeupdate');
  assert.ok(s.log.includes('buffered'));
});
test('trusted hold accelerates only during press and suppresses the resulting click',()=>{
  const s=setup({options:{hold:true}});
  s.controls.bar(true); s.video.play(); s.fire('pointerdown',{pointerType:'mouse'}); s.advance();
  assert.ok(s.log.includes('hold-start'));
  s.fire('pointerup'); s.fire('click'); s.advance();
  assert.ok(s.log.includes('hold-end'));
  assert.equal(s.video.paused,false);
});
test('drag, cancel, live and modifiers do not arm hold',()=>{
  for(const cancel of ['pointercancel','pointermove','blur']){
    const s=setup({options:{hold:true}}); s.controls.bar(true); s.video.play();
    s.fire('pointerdown',{pointerType:'mouse'}); s.fire(cancel,{clientX:260}); s.advance();
    assert.ok(!s.log.includes('hold-start'));
  }
  for (const live of [true,false]){
    const s=setup({live,options:{hold:true}}); s.controls.bar(true); s.video.play();
    s.fire('pointerdown',{pointerType:'mouse',ctrlKey:!live}); s.advance();
    assert.ok(!s.log.includes('hold-start'));
  }
});
