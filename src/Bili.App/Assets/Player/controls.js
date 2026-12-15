// Called only in the active official video document or its live player.
// Keep the provider's own player, controls, advertisements and access decisions.
((live, startMuted, showComments, options) => {
  'use strict';
  if (location.origin !== 'https://www.bilibili.com' ||
      (live ? location.pathname !== '/blackboard/live/live-activity-player.html' :
        !/^\/video\/(?:BV[a-zA-Z\d]{10}|av\d+)\/?$/i.test(location.pathname))) return;
  if (window.__biliDesktop) return;
  const send = value => window.chrome.webview.postMessage(value);
  const root = () => live ? document : document.getElementById('bilibili-player');
  const pick = selector => root()?.querySelector(selector);
  const media = () => pick('video,bwp-video');
  const quiet = v => v.muted || v.volume <= 0;
  let lastVolume = .35, listening, initial = true, fitted = live, comments = live;
  let previous, level, paused, ready = false, interacted = false, played = false;
  let press, pendingClick, playbackChange = 0;
  let qualityControl, qualityKey, startRequested = false;
  let presented = live, checkingFit = false, candidate, lastFitRequest = -Infinity;
  let held, mediaRevision = 0;
  const startupDeadline = performance.now() + 22000;
  // WinUI starts the requested video. Some cold page loads then rebuild the
  // player, losing both web fullscreen and the initial play action. Try the
  // official Play control once, never override a user pause or a site dialog.
  const promptSelector = '.bili-mini-mask, .bili-mini-login, [role=dialog][aria-modal=true], .coin-operated-m, .collection-m, .bili-dialog-m, .bili-fav-box';
  let promptOpen = false;
  function hasPrompt() {
    const dialogs = document.querySelectorAll(promptSelector);
    const open = Array.from(dialogs).some(d => d.getClientRects().length && getComputedStyle(d).visibility !== 'hidden');
    if (promptOpen !== open) {
      promptOpen = open;
      send(open ? 'prompt-open' : 'prompt-closed');
    }
    return open;
  }
  // Watch visibility on the site's modal elements only. Mutations from the
  // timeline and scrolling comments must not trigger a document layout read.
  const visibility = new MutationObserver(hasPrompt);
  function observePrompts() {
    visibility.disconnect();
    for (const el of document.querySelectorAll(promptSelector))
      visibility.observe(el, {attributes:true, attributeFilter:['class','style','hidden','aria-modal']});
    hasPrompt();
  }
  function containsPrompt(nodes) {
    for (const n of nodes)
      if (n.nodeType === 1 && (n.matches(promptSelector) || (n.childElementCount && n.querySelector(promptSelector)))) return true;
    return false;
  }
  const prompts = new MutationObserver(records => {
    if (records.some(r => containsPrompt(r.addedNodes) || containsPrompt(r.removedNodes))) observePrompts();
  });
  prompts.observe(document.documentElement || document, {childList:true, subtree:true});
  observePrompts();
  // Use the official page's toolbar. Never confirm a payment or select
  // a folder here. The user makes those choices in the site's own dialog.
  const actions = ['.video-like', '.video-coin', '.video-fav'];
  let actionMask, toolbar;
  function reportActions() {
    if (!toolbar) return;
    const mask = actions.reduce((bits, selector, i) => {
      const el = toolbar.querySelector(selector);
      const on = el && (el.classList.contains('on') || el.classList.contains('active') ||
        el.getAttribute('aria-pressed') === 'true');
      return on ? bits | (1 << i) : bits;
    }, 0);
    if (mask !== actionMask) {
      actionMask = mask;
      send('reactions:' + mask);
    }
  }
  const actionObserver = new MutationObserver(reportActions);
  function trackActions() {
    if (live || toolbar?.isConnected) return;
    const node = document.querySelector('.video-toolbar-left');
    if (!node?.querySelector) return;
    toolbar = node;
    actionObserver.disconnect();
    actionObserver.observe(node, {childList:true, subtree:true, attributes:true,
      attributeFilter:['class','aria-pressed']});
    reportActions();
  }
  function react(id, part, index) {
    trackActions();
    if (live || !presented || hasPrompt() || !Number.isInteger(index) || index < 0 || index >= actions.length ||
        location.pathname.split('/')[2] !== id || Number(new URLSearchParams(location.search).get('p') || 1) !== part) return false;
    trackActions();
    const el = toolbar?.querySelector(actions[index]);
    if (!el?.isConnected || el.getAttribute('aria-disabled') === 'true' || el.matches(':disabled')) return false;
    if (index !== 0 && document.head && !document.getElementById('bili-action-dialogs')) {
      // A web-fullscreen player can otherwise paint above the site's form.
      const style = document.createElement('style');
      style.id = 'bili-action-dialogs';
      style.textContent = `
        :is(.coin-operated-m,.collection-m,.bili-fav-box),
        .bili-dialog-m:has(:is(.coin-operated-m,.collection-m,.bili-fav-box)) {
          z-index: 2147483600 !important;
        }
        .bili-dialog-m:has(:is(.coin-operated-m,.collection-m,.bili-fav-box)) .bili-dialog,
        :is(.coin-operated-m,.collection-m,.bili-fav-box) {
          max-height: calc(100vh - 12px) !important;
          max-width: calc(100vw - 12px) !important;
          overflow-y: auto !important;
        }`;
      document.head.appendChild(style);
    }
    el.click();
    return true;
  }
  function finishStartup(v) {
    if (live || interacted || document.hidden || v !== media()) return;
    if (hasPrompt()) {
      if (!played && v.paused) send('site-prompt');
      return;
    }
    if (!played && !startRequested && v.paused && !v.ended && v.readyState >= 2) {
      const playButton = pick('.bpx-player-ctrl-play');
      if (!playButton) return;
      startRequested = true;
      playButton.click();
      setTimeout(() => { if (!played && !interacted && v.paused) send('click-to-start'); }, 1300);
    }
    if (pick('.bpx-player-container')?.dataset.screen === 'normal') fit();
  }
  const touched = e => { if (e.isTrusted) interacted = true; };
  document.addEventListener('pointerdown', touched, true);
  document.addEventListener('keydown', touched, true);
  // The menu may mark a manual quality active while the old resolution is
  // still playing. In that interval the site drops a second automatic click.
  let switching;
  const qualityItem = id => Array.from(root()?.querySelectorAll('.bpx-player-ctrl-quality-menu-item') ?? [])
    .find(el => el.dataset.value === String(id));
  const selected = el => el?.classList.contains('bpx-state-active');
  function clearSwitch() {
    if (!switching) return;
    switching.video.removeEventListener('resize', pictureChanged);
    clearTimeout(switching.timer);
    switching = null;
  }
  // The native video resize event precedes the site's own completion handler.
  // Let the new stream settle before delivering an explicit return to Auto.
  function pictureChanged() {
    if (!switching) return;
    clearTimeout(switching.timer);
    switching.timer = setTimeout(finishSwitch, 600);
  }
  function finishSwitch() {
    const pending = switching;
    clearSwitch();
    if (!pending?.automatic || pending.video !== media() || hasPrompt() ||
        !selected(qualityItem(pending.value))) return;
    const auto = qualityItem(0);
    if (auto && !selected(auto)) auto.click();
  }
  function selectQuality(value) {
    if (live || hasPrompt() || !Number.isInteger(value) || value < 0 || value > 999) return false;
    const el = qualityItem(value), v = media();
    if (!el) return false;
    if (!value && switching && switching.video === v && selected(qualityItem(switching.value))) {
      switching.automatic = true;
      return 'queued';
    }
    clearSwitch();
    if (selected(el)) return true;
    if (value && v && !el.querySelector('.bpx-player-ctrl-quality-badge')?.textContent.trim()) {
      const auto = qualityItem(0);
      const same = selected(auto) && auto.textContent.includes(el.textContent.trim());
      if (!same) {
        switching = {video:v, value, automatic:false, timer:setTimeout(finishSwitch,12000)};
        v.addEventListener('resize', pictureChanged, {once:true});
      }
    }
    el.click();
    return true;
  }
  document.addEventListener('click', e => {
    if (switching && e.isTrusted && e.target.closest?.('.bpx-player-ctrl-quality-menu-item')) clearSwitch();
  }, true);
  function qualityChanged() {
    if (!qualityControl?.isConnected) {
      listenQuality();
      return;
    }
    const el = qualityControl.querySelector('.bpx-player-ctrl-quality-menu-item.bpx-state-active');
    if (!el) return;
    const key = el.dataset.value + ':' + el.querySelector('.bpx-player-ctrl-quality-text')?.textContent;
    if (key !== qualityKey) {
      qualityKey = key;
      send('quality-changed');
    }
  }
  const qualityObserver = new MutationObserver(qualityChanged);
  function listenQuality() {
    const control = pick('.bpx-player-ctrl-quality');
    if (!control || control === qualityControl) return;
    qualityObserver.disconnect();
    qualityControl = control;
    qualityObserver.observe(control, {subtree:true, childList:true, characterData:true,
      attributes:true, attributeFilter:['class']});
    qualityChanged();
  }
  function reportReady(v) {
    if (!ready && v.readyState >= 1 && v.videoWidth > 0 && v.videoHeight > 0) {
      ready = true;
      if (live) send('media-ready');
      if (!live) setTimeout(() => {
        const active = media();
        if (!active || interacted) return;
        if (active.readyState >= 2) finishStartup(active);
        else active.addEventListener('canplay', () => setTimeout(() => finishStartup(active), 350), {once:true});
      }, 1800);
    }
  }
  function sync() {
    const v = media();
    if (!v || v !== listening) return;
    if (v.volume > 0) lastVolume = v.volume;
    const value = quiet(v);
    if (value !== previous) {
      previous = value;
      send(value ? 'sound-off' : 'sound-on');
    }
    const current = value ? 0 : Math.max(1, Math.round(v.volume * 100));
    if (level !== current) {
      level = current;
      send('level:' + current);
    }
  }
  function setVolume(percent) {
    const v = media();
    if (!v || !Number.isInteger(percent) || percent < 0 || percent > 100) return false;
    initial = false;
    if (v.volume > 0) lastVolume = v.volume;
    v.volume = percent / 100;
    v.muted = percent === 0;
    sync();
    return true;
  }
  function playbackState() {
    const v = media();
    if (!v || v !== listening || paused === v.paused) return;
    paused = v.paused;
    playbackChange++;
    send(paused ? 'paused' : 'resumed');
    if (compactClock) clock();
  }
  function playPause() {
    const v = media();
    if (!v || hasPrompt()) return false;
    interacted = true;
    if (!v.paused) v.pause();
    else v.play()?.catch(() => send('click-to-start'));
    playbackState();
    return true;
  }
  // Use the current part's media clock. No polling or page-wide timer.
  let clockKey, lastSecond, lastDuration, compactClock = false, watched = false, ended = false;
  function reduceClock(reduce, revision) {
    if (live || revision !== mediaRevision || typeof reduce !== 'boolean' || reduce === compactClock) return;
    compactClock = reduce;
    clock(); // Publish current values on a transition, even between timeupdate events.
  }
  const validRate = rate => [.5,.75,1,1.25,1.5,1.75,2,2.5,3].includes(rate);
  let desiredRate = validRate(options.speed) ? options.speed : 1;
  function speed(value, temporary = false) {
    const v = media();
    if (live || !v || v !== listening || !validRate(value) || value !== desiredRate && hasPrompt()) return false;
    try {
      v.playbackRate = value;
      if (!temporary) desiredRate = value;
      return v.playbackRate === value;
    } catch { return false; }
  }
  function danmaku(on) {
    if (live || typeof on !== 'boolean' || hasPrompt()) return false;
    const input = pick('.bpx-player-dm-switch input');
    if (!input || input.disabled) return false;
    if (input.checked !== on) input.click();
    if (input.checked !== on) return false;
    showComments = on;
    comments = true;
    return true;
  }
  function buffer(v) {
    let end = 0;
    try {
      const b = v.buffered;
      for (let i=0; b && i<b.length; i++) {
        if (b.start(i) <= v.currentTime+.02 && b.end(i) >= v.currentTime) {
          end = Math.round(Math.min(v.duration, b.end(i))*1000);
          break;
        }
      }
    } catch { /* The site can replace its ranges during a seek. */ }
    return Number.isFinite(end) && end > 0 ? end : 0;
  }
  const clockEvents = ['durationchange','loadeddata','timeupdate','progress','seeking','seeked','ended','emptied'];
  function clock(event) {
    const v = listening;
    if (live || !v || v !== media()) return;
    // Some player elements advance the clock before they deliver canplay.
    if (event && !presented) {
      if (event.type === 'seeking' || event.type === 'emptied') {
        candidate = submittedVideo = submittedSource = null;
      } else scheduleFit();
    }
    const length = v.duration, pos = v.currentTime;
    if (buffering && pos !== waitingAt) clearWait();
    // Seeking drops readyState to HAVE_METADATA during rebuffering. Keep
    // the requested time and scale until metadata actually disappears.
    const valid = v.readyState >= (presented ? 1 : 2) && Number.isFinite(length) && length > 0 &&
      length <= 604800 && Number.isFinite(pos);
    if (valid && event?.type === 'timeupdate' && presented && played && !v.paused && !v.seeking &&
        !v.ended && pos > 0 && !document.hidden) {
      if (!watched && !hasPrompt()) { watched = true; send('watching'); }
      if (pos < length - .5) ended = false;
    }
    if (valid && event?.type === 'ended' && presented && played && v.ended && !ended &&
        Math.abs(length - pos) < 1 && !hasPrompt()) {
      ended = true;
      send('part-ended');
    }
    // Only ordinary playing updates can be skipped. The progress strip and
    // whole-second bookmarks stay current. Seek, pause, restart, duration
    // changes and completion use the full millisecond clock without delay.
    const second = Math.floor(pos);
    if (compactClock && valid && !v.paused && !v.seeking && !v.ended &&
        (event?.type === 'timeupdate' || event?.type === 'progress') &&
        second === lastSecond && length === lastDuration) return;
    lastSecond = valid ? second : undefined;
    lastDuration = valid ? length : undefined;
    const key = valid ? Math.round(Math.min(length, Math.max(0,pos))*1000) + ':' +
      Math.round(length*1000) + ':' + buffer(v) : '0:0:0';
    if (clockKey === key) return;
    clockKey = key;
    send('timeline:' + key);
  }
  function seek(seconds, revision = mediaRevision) {
    if (revision !== mediaRevision) return false;
    const v = media();
    if (live || !v || v !== listening || !Number.isFinite(seconds) || v.readyState < 1 ||
        !Number.isFinite(v.duration) || !(v.duration > 0) || v.duration > 604800 || hasPrompt()) return false;
    try {
      v.currentTime = Math.min(v.duration, Math.max(0,seconds));
      interacted = true;
      clock();
      return true;
    } catch { return false; }
  }
  let lastMove = -Infinity, barVisible = false, full = false, barStyle;
  function bar(on) {
    if (barVisible === !!on) return;
    barVisible = !!on;
    lastMove = -Infinity;
    if (document.head && !barStyle && on) {
      barStyle = document.createElement('style');
      barStyle.id = 'bili-desktop-controls';
      barStyle.textContent = live ? `
        .web-player-controller-bg, .web-player-controller-wrap { visibility:hidden !important; pointer-events:none !important; }
      ` : `
        #bilibili-player .bpx-player-control-bottom,
        #bilibili-player .bpx-player-progress-wrap { visibility:hidden !important; pointer-events:none !important; }
      `;
      document.head.appendChild(barStyle);
    }
    if (barStyle && !on) { barStyle.remove(); barStyle = null; }
  }
  function revealTimeline(e) {
    if (!e.isTrusted || (!barVisible && (!full || e.clientY < innerHeight * .55)) || document.hidden) return;
    const now = performance.now();
    if (now - lastMove < 350 || hasPrompt()) return;
    lastMove = now;
    send('show-timeline');
  }
  // Capture in the player window before page handlers can stop propagation
  // to the document. Mouse and pointer events for one move share a throttle.
  for (const type of ['pointermove', 'mousemove'])
    window.addEventListener(type, revealTimeline, {capture:true, passive:true});
  function screenMode(on) {
    full = !!on;
  }
  function picture(target, v) {
    if (!v) return false;
    if (target === v) return true;
    if (target.closest?.('a,button,input,textarea,select,[role=button],[role=slider],[contenteditable=true],.bpx-player-control-wrap,.bpx-player-control-bottom')) return false;
    const plane = target.closest?.('.bpx-player-video-area,.bpx-player-video-wrap,.bpx-player-dm-wrap,.bpx-player-video-perch,.bpx-player-video-top,.bpx-player-dm-mask');
    return !!plane && root()?.contains(plane);
  }
  // Own only plain clicks on the picture. Letting the first click reach
  // the provider can schedule a pause even after a double click has won.
  let holdTimer;
  function releaseHold() {
    clearTimeout(holdTimer);
    if (press?.active) {
      press.active = false;
      send('hold-end');
    }
  }
  function abortHold() {
    releaseHold();
    press = null;
  }
  window.addEventListener('blur', abortHold, true);
  window.addEventListener('pointerup', releaseHold, true);
  window.addEventListener('pointermove', e => {
    if (press && Math.hypot(press.x-e.clientX, press.y-e.clientY) > 6) releaseHold();
  }, true);
  document.addEventListener('pointerdown', e => {
    if (!e.isTrusted) return;
    abortHold();
    const v = media();
    press = e.button === 0 && picture(e.target, v)
      ? {v, x:e.clientX, y:e.clientY, paused:v.paused, change:playbackChange} : null;
    if (press && !live && options.hold && barVisible && e.pointerType === 'mouse' && !v.paused &&
        !e.ctrlKey && !e.shiftKey && !e.altKey && !e.metaKey && !hasPrompt()) {
      const start = press;
      holdTimer = setTimeout(() => {
        if (start !== press || v !== media() || document.hidden || v.paused || v.ended || !barVisible || hasPrompt()) return;
        press.active = press.held = true;
        send('hold-start');
      }, 380);
    }
  }, true);
  document.addEventListener('pointercancel', abortHold, true);
  document.addEventListener('click', e => {
    if (!e.isTrusted) return;
    clearTimeout(pendingClick);
    const p = press;
    abortHold();
    if (p?.held) {
      e.preventDefault();
      e.stopImmediatePropagation();
      return;
    }
    if (!p || e.button !== 0 || e.detail < 1 || e.ctrlKey || e.shiftKey || e.altKey || e.metaKey ||
        p.v !== media() || p.v.ended || !picture(e.target, p.v) || hasPrompt() ||
        Math.hypot(p.x - e.clientX, p.y - e.clientY) > 6) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    if (e.detail !== 1) return;
    pendingClick = setTimeout(() => {
      if (p.v === media() && playbackChange === p.change && p.v.paused === p.paused &&
          !document.hidden && !p.v.ended) playPause();
    }, 300);
  }, true);
  document.addEventListener('dblclick', e => {
    if (!e.isTrusted || e.button !== 0 || e.ctrlKey || e.shiftKey || e.altKey || e.metaKey ||
        !picture(e.target, media()) || hasPrompt()) return;
    clearTimeout(pendingClick);
    abortHold();
    e.preventDefault();
    e.stopImmediatePropagation();
    const edge = e.clientX / innerWidth;
    if (!live && options.edges && (edge < .3 || edge > .7)) {
      if (seek(media().currentTime + (edge < .3 ? -10 : 10))) send('show-timeline');
      return;
    }
    send('toggle-fullscreen');
  }, true);
  document.addEventListener('wheel', e => {
    if (!e.isTrusted || e.ctrlKey || e.shiftKey || e.altKey || e.metaKey || !e.deltaY ||
        Math.abs(e.deltaX || 0) > Math.abs(e.deltaY)) return;
    const v = media();
    if (!v || (!picture(e.target, v) && !e.target.closest?.('.bpx-player-ctrl-volume')) || hasPrompt()) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    const step = e.deltaMode || Math.abs(e.deltaY) >= 50 ? 5 : Math.max(1,Math.round(Math.abs(e.deltaY) / 10));
    const current = quiet(v) ? 0 : Math.round(v.volume * 100);
    setVolume(Math.max(0, Math.min(100, current - Math.sign(e.deltaY) * step)));
  }, {capture:true, passive:false});
  function setQuiet(mute) {
    const v = media();
    if (!v) return false;
    if (v.volume > 0) lastVolume = v.volume;
    if (quiet(v) !== mute) {
      // The site's mute button can use either muted or a volume of zero.
      const icon = pick(mute ? '.bpx-player-ctrl-volume-icon' : '.bpx-player-ctrl-muted-icon');
      if (icon && getComputedStyle(icon).display !== 'none') icon.click();
      if (mute && !quiet(v)) v.muted = true;
      if (!mute) {
        if (!(v.volume > 0)) v.volume = lastVolume;
        if (v.muted) v.muted = false;
      }
    }
    sync();
    return quiet(v) === mute;
  }
  function toggle() {
    const v = media();
    if (!v) return false;
    initial = false;
    return setQuiet(!quiet(v));
  }
  // The site can deliver a decoded picture well before its toolbar. Size
  // only its own player for this interval, then hand layout back to it.
  let initialLayout;
  function sizeFirstPicture() {
    if (live || initialLayout || !document.head || !root() || hasPrompt()) return;
    initialLayout = document.createElement('style');
    initialLayout.id = 'bili-first-layout';
    initialLayout.textContent = `
      html { overflow:hidden !important }
      .left-container:has(#bilibili-player) { position:relative !important; z-index:auto !important }
      #bilibili-player { position:fixed !important; inset:0 !important; z-index:100000 !important; background:#000 }
      #bilibili-player, #bilibili-player :is(.bpx-docker-major,.bpx-player-container,.bpx-player-primary-area,.bpx-player-video-area) {
        width:100vw !important; height:100vh !important; margin:0 !important; padding:0 !important;
        max-height:none !important; flex:none !important;
      }`;
    document.head.appendChild(initialLayout);
  }
  let handoffPending = false;
  function releaseFirstLayout() {
    // Don't toggle styles and force layout while the media is buffering.
    // Handoff can wait until the guarded picture is safe to present.
    if (!presented || !initialLayout || handoffPending) return;
    handoffPending = true;
    const deadline = performance.now() + 2200;
    let last;
    // The site can report "web" several frames before the parent container
    // actually changes position. Measure the natural layout synchronously
    // and reinstate the guard before paint if it would expose the page.
    function verifyLayout() {
      const v = media();
      const mode = pick('.bpx-player-container')?.dataset.screen;
      let safe = false;
      if (v && v === listening && (mode === 'web' || mode === 'full')) {
        initialLayout.disabled = true;
        try {
          safe = occupiesViewport(v) && (hasPrompt() || foregroundPicture());
          if (safe && last === v) {
            initialLayout.remove();
            initialLayout = null;
            handoffPending = false;
            return;
          }
        } finally {
          if (initialLayout) initialLayout.disabled = false;
        }
      }
      last = safe ? v : null;
      if (performance.now() < deadline) requestAnimationFrame(verifyLayout);
      else handoffPending = false;
    }
    requestAnimationFrame(verifyLayout);
  }
  function foregroundPicture() {
    if (!initialLayout || hasPrompt()) return false;
    const player = root();
    const w = innerWidth, h = innerHeight;
    return [[3,3],[w-4,3],[3,h-4],[w-4,h-4],[w/2,h/2]]
      .every(([x,y])=>player?.contains(document.elementFromPoint(x,y)));
  }
  // The provider's web mode can be exited using the site toolbar. Keep
  // guarding this single attribute after the bounded startup observer ends.
  let layoutContainer;
  const layout = new MutationObserver(() => {
    if (presented && layoutContainer === pick('.bpx-player-container') && !hasPrompt())
      fitted = fit();
  });
  function observeLayout() {
    const el = pick('.bpx-player-container');
    if (!el || el === layoutContainer) return;
    layout.disconnect();
    layoutContainer = el;
    layout.observe(el, {attributes:true, attributeFilter:['data-screen']});
  }
  function fit() {
    const el = pick('.bpx-player-container');
    if (el?.dataset.screen === 'web' || el?.dataset.screen === 'full') {
      releaseFirstLayout();
      return true;
    }
    if (el) sizeFirstPicture();
    if (el?.dataset.screen !== 'normal') return false;
    const button = pick('.bpx-player-ctrl-web');
    const now = performance.now();
    if (button && now - lastFitRequest >= 500) {
      lastFitRequest = now;
      button.click();
      if (el.dataset.screen === 'web' || el.dataset.screen === 'full') {
        releaseFirstLayout();
        return true;
      }
    }
    return false;
  }
  function covers(r) {
    return Math.abs(r.left) <= 3 && Math.abs(r.top) <= 3 &&
      r.width >= innerWidth - 3 && r.height >= innerHeight - 3;
  }
  function occupiesViewport(v) {
    if (innerWidth < 2 || innerHeight < 2) return false;
    const container = pick('.bpx-player-container');
    if (container?.dataset.screen !== 'web' && container?.dataset.screen !== 'full' &&
        (!container || !foregroundPicture())) return false;
    const r = v.getBoundingClientRect();
    if (covers(r)) return true;
    // A centered portrait or wide picture may be letterboxed inside a
    // full-screen player. Do not stretch it to match the window aspect.
    return r.width > 1 && r.height > 1 && covers(container.getBoundingClientRect()) &&
      (r.width >= innerWidth - 3 || r.height >= innerHeight - 3) &&
      Math.abs(2*r.left + r.width - innerWidth) <= 5 && Math.abs(2*r.top + r.height - innerHeight) <= 5;
  }
  function present() {
    // Resume only the automatic playback that we paused for layout.
    if (!presented || !held) return;
    const v = held;
    held = null;
    if (interacted || v !== media() || !v.paused || v.ended || hasPrompt()) return;
    v.play()?.catch(() => send('click-to-start'));
  }
  // Metadata and even "playing" can precede the site's first layout. Wait
  // for the same media element to fill the viewport on successive paints.
  function hasPicture(v) {
    // The compositor can already have the video while the player is still
    // waiting for other tracks. Metadata by itself never qualifies.
    return v.readyState >= 2 || (v.readyState === 1 && v === submittedVideo &&
      v.currentSrc === submittedSource && !v.seeking && !v.error);
  }
  function checkFit() {
    checkingFit = false;
    if (presented || performance.now() > startupDeadline) return;
    const v = media();
    if (!v || v !== listening || !hasPicture(v)) {
      candidate = null;
      return;
    }
    fitted = fit();
    if (v.videoWidth && v.videoHeight && occupiesViewport(v)) {
      if (candidate === v) {
        presented = true;
        candidate = submittedVideo = submittedSource = null;
        send('media-ready');
        if (fitted) releaseFirstLayout();
        if (!played && !held && v.paused) finishStartup(v);
        return;
      }
      candidate = v;
    } else candidate = null;
    scheduleFit();
  }
  function scheduleFit() {
    if (presented || checkingFit || !listening || !hasPicture(listening) || performance.now() > startupDeadline) return;
    checkingFit = true;
    requestAnimationFrame(checkFit);
  }
  // Only one delayed notification per interruption. No timer during normal playback.
  let waitTimer, waitingAt, buffering = false;
  function clearWait() {
    if (waitTimer) clearTimeout(waitTimer);
    waitTimer = null;
    if (buffering) send('buffered');
    buffering = false;
  }
  function waiting() {
    const v = listening;
    if (waitTimer || buffering || !played || !presented || v.paused || v.ended || v.seeking) return;
    const at = waitingAt = v.currentTime;
    waitTimer = setTimeout(() => {
      waitTimer = null;
      if (v !== media() || v !== listening || v.paused || v.ended || v.seeking ||
          v.currentTime !== at || document.hidden || hasPrompt()) return;
      buffering = true;
      send('buffering');
    }, 2200);
  }
  function started() {
    clearWait();
    played = true;
    if (listening) reportReady(listening);
    scheduleFit();
    if (initial) {
      if (!live && !interacted && !hasPrompt()) speed(desiredRate);
      if (!interacted && Number.isInteger(options.volume) && options.volume > 0 && options.volume <= 100)
        listening.volume = options.volume / 100;
      initial = false;
      setQuiet(startMuted);
    }
    sync();
    playbackState();
    if (live) send('playing');
    else if (!presented && !interacted && listening && !listening.paused && !occupiesViewport(listening) && !hasPrompt()) {
      held = listening;
      listening.pause();
    }
  }
  // A submitted frame and a fitted surface are separate milestones. Some
  // provider elements expose no frame callback; leave that sample absent.
  let frameReported = false, submittedVideo, submittedSource;
  function measureFirstFrame(v) {
    if (frameReported || typeof v.requestVideoFrameCallback !== 'function') return;
    try {
      v.requestVideoFrameCallback(() => {
        if (frameReported || v !== listening || v !== media()) return;
        frameReported = true;
        if (!presented && !v.seeking) {
          submittedVideo = v;
          submittedSource = v.currentSrc;
        }
        send('first-frame');
        // A submitted frame can precede loadeddata by several paints.
        // Keep both independent layout checks even on this path.
        scheduleFit();
      });
    } catch { /* Optional measurement must never block playback. */ }
  }
  const fitEvents = ['loadeddata','canplay','resize'];
  function dataOrLayout(event) {
    if (!presented) scheduleFit();
    else if (!played && !held && listening?.paused && event.type !== 'resize' &&
             event.target === listening && listening.readyState >= 2)
      finishStartup(listening);
  }
  function attach() {
    const v = media();
    if (!v) return;
    if (!live && !discoveryDone && observedRoot !== root()) {
      observedRoot = root();
      observer.disconnect();
      observer.observe(observedRoot, discoveryOptions);
    }
    if (v !== listening) {
      const carrySound = !!listening && !initial && previous !== undefined;
      if (listening) {
        clearWait();
        listening.removeEventListener('waiting', waiting);
        for (const type of ['pause','ended','seeking','emptied']) listening.removeEventListener(type, clearWait);
        listening.removeEventListener('volumechange', sync);
        listening.removeEventListener('playing', started);
        listening.removeEventListener('pause', playbackState);
        listening.removeEventListener('play', playbackState);
        if (!live) for (const type of fitEvents) listening.removeEventListener(type, dataOrLayout);
        if (!live) for (const type of clockEvents) listening.removeEventListener(type, clock);
      }
      held = candidate = submittedVideo = submittedSource = null;
      clearSwitch();
      listening = v;
      measureFirstFrame(v);
      v.addEventListener('waiting', waiting);
      for (const type of ['pause','ended','seeking','emptied']) v.addEventListener(type, clearWait);
      v.addEventListener('volumechange', sync);
      v.addEventListener('playing', started);
      v.addEventListener('pause', playbackState);
      v.addEventListener('play', playbackState);
      if (!live) {
        for (const type of fitEvents) v.addEventListener(type, dataOrLayout);
        send('media:' + ++mediaRevision);
        clockKey = lastSecond = lastDuration = undefined;
        for (const type of clockEvents) v.addEventListener(type, clock);
        clock();
      }
      playbackState();
      if (carrySound) {
        // A replacement element starts at full volume even when its
        // predecessor was muted. Apply the level before enabling audio.
        if (previous) v.muted = true;
        v.volume = lastVolume;
        if (!previous) v.muted = false;
      } else if (initial) {
        if (startMuted) v.muted = true;
        if (Number.isInteger(options.volume) && options.volume > 0 && options.volume <= 100) {
          lastVolume = options.volume / 100;
          v.volume = lastVolume;
        }
      }
      if (!live && !hasPrompt()) speed(desiredRate);
      if (!v.paused && v.readyState >= 2) started();
    }
    reportReady(v);
    if (!live) {
      trackActions();
      listenQuality();
      observeLayout();
      if (!checkingFit && (!presented || !fitted || layoutContainer?.dataset.screen === 'normal')) fitted = fit();
    }
    scheduleFit();
    if (!comments) {
      const input = pick('.bpx-player-dm-switch input');
      if (input) {
        if (input.checked !== showComments) input.click();
        comments = true;
      }
    }
    if (fitted && comments && (live || qualityControl)) stopDiscovery();
  }
  window.__biliDesktop = Object.freeze({react, toggle, fit, present, listenQuality, selectQuality, playPause, setVolume, seek, screenMode, bar, speed, danmaku, reduceClock});
  // Limit startup discovery to the player once found. The prompt observer
  // remains independent so site dialogs outside the player always work.
  let observedRoot = null, discoveryDone = false, attachPending = false;
  const discoveryOptions = {childList:true, subtree:true, attributes:true, attributeFilter:['data-screen']};
  const observer = new MutationObserver(() => {
    if (discoveryDone || attachPending) return;
    attachPending = true;
    requestAnimationFrame(() => {
      attachPending = false;
      if (!discoveryDone) attach();
    });
  });
  function stopDiscovery() {
    discoveryDone = true;
    observer.disconnect();
    observedRoot = null;
  }
  observer.observe(document.documentElement || document, discoveryOptions);
  setTimeout(stopDiscovery, 20000);
  if (!live) document.addEventListener('DOMContentLoaded', trackActions, {once:true});
  // Site quality changes may replace the underlying media element.
  document.addEventListener('loadedmetadata', e => { if (e.target === media()) attach(); }, true);
  document.addEventListener('playing', e => { if (e.target !== listening && e.target === media()) attach(); }, true);
  document.addEventListener('focusin', e => {
    send(e.target.matches('input:not([type=checkbox]):not([type=range]),textarea,[contenteditable=true]') ? 'editing' : 'viewing');
  }, true);
  document.addEventListener('focusout', () => send('viewing'), true);
  attach();
})(__LIVE__, __MUTED__, __COMMENTS__, __OPTIONS__);
