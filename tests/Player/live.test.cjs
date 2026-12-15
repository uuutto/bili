'use strict';
const { test } = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const script = fs.readFileSync(require.resolve('../../src/Bili.App/Assets/Host/player.js'),'utf8');

function page(dm=1) {
  const origin='https://www.bilibili.com';
  const address=origin+'/blackboard/live/live-activity-player.html?cid=1000&danmaku='+dm+'&quality=1';
  const output=[], status=[];
  const frame={
    style:{}, addEventListener(){},
    contentWindow:{postMessage(payload,target) {
      assert.equal(target,origin);
      assert.ok(payload.startsWith('setPlayer-'));
      output.push(JSON.parse(payload.slice('setPlayer-'.length)));
    }}
  };
  let event, message;
  const context={
    window:{chrome:{webview:{
      postMessage(value){status.push(value);},
      addEventListener(type,cb){message=cb;}
    }}, addEventListener(type,cb){if(type==='message')event=cb;}},
    document:{getElementById:()=>frame,documentElement:{clientWidth:800,clientHeight:450}},
    location:{hash:'#'+encodeURIComponent(address)}, URL,
    ResizeObserver:class {observe(){}}
  };
  vm.runInNewContext(script,context);
  return {
    api:context.window.__biliLiveQuality,frame,output,status,
    setting(data){message({data});},
    quality(){return output.filter(m=>m.type==='switchQuality').map(m=>m.value);},
    playing(quality='400', qns=['10000','400','250','150','80'], overrides={}){
      event({origin,source:frame.contentWindow,data:'playerOperation-'+JSON.stringify({type:'playing',
        value:{quality,qualityCandidates:qns.map(qn=>({qn,desc:"档位"+qn,playurl:"hidden"}))}}),...overrides});
    }
  };
}

test('live economy only requests an offered lower quality, once, and restores on exit',()=>{
  const p=page();
  p.playing();
  assert.deepEqual(p.quality(),[]);
  p.setting('quality-low');
  p.setting('quality-low');
  p.playing('80');
  assert.deepEqual(p.quality(),['80']);
  p.setting('quality-normal');
  p.setting('quality-normal');
  p.playing();
  assert.deepEqual(p.quality(),['80','400']);
  assert.equal(p.status.filter(s=>s==='playing').length,3);
});

test('initial live preference can arrive before the player and uses room candidates',()=>{
  const p=page();
  p.setting('quality-low');
  p.playing('250',['10000','250','150','auto']);
  p.playing('250',['10000','250','150','auto']);
  assert.deepEqual(p.quality(),['150']);
  p.setting('quality-normal');
  assert.deepEqual(p.quality(),['150','250']);
});

test('unknown and untrusted messages never select quality',()=>{
  const p=page();
  p.setting('quality-low');
  p.playing('400',['80','400'],{origin:'https://example.com'});
  p.playing('400',['80','400'],{source:{}});
  assert.deepEqual(p.status,[]);
  p.playing('auto',['150','250']);
  p.playing('250',['bad','0','900000','250','10000']);
  p.setting('quality-normal');
  assert.deepEqual(p.quality(),[]);
});

test('a later manual choice is not overwritten on leaving minimal mode',()=>{
  const p=page();
  p.playing();
  p.setting('quality-low');
  p.playing('80');
  p.playing('150');
  p.setting('quality-normal');
  assert.deepEqual(p.quality(),['80']);
});

test('live comments suppressed at startup can be re-enabled after the view changes',()=>{
  const p=page(0);
  assert.equal(new URL(p.frame.src).searchParams.get('danmaku'),'1');
  p.playing();
  p.setting('danmaku-on');
  assert.deepEqual(p.output.filter(o=>o.type==='setDanmaku').map(m=>m.value.display),[false,true]);
});

test('native live menu only exposes room quality choices and respects a manual override',()=>{
  const p=page();
  p.playing('250',['400','250',80,'250','auto','abc']);
  const rows=JSON.parse(JSON.stringify(p.api.choices()));
  assert.deepEqual(rows,[[400,'档位400','',false],[250,'档位250','',true],[80,'档位80','',false]]);
  assert.equal(p.api.select(99999),false);
  assert.equal(p.api.select('400'),false);
  assert.equal(p.api.select(250),true);
  p.setting('quality-low');
  p.playing('80');
  assert.equal(p.api.select(400),true);
  p.setting('quality-normal');
  assert.deepEqual(p.quality(),['80','400']);
});
