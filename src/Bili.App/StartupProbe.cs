#if BILI_QA
namespace Bili.Desktop;

internal sealed partial class WebSurface
{
    // Only relative timestamps and broad asset types leave the page.
    internal const string StartupProbe = """
        (() => {
          if (location.origin !== 'https://www.bilibili.com' || !location.pathname.startsWith('/video/')) return;
          const marks = {};
          const tasks = [];
          const mark = key => marks[key] ??= Math.round(performance.now());
          mark('document');
          try {
            new PerformanceObserver(batch => {
              for (const t of batch.getEntries()) if (tasks.length < 20)
                tasks.push([Math.round(t.startTime), Math.round(t.duration)]);
            }).observe({type:'longtask'});
          } catch {}
          for (const type of ['loadstart','loadedmetadata','loadeddata','canplay','playing','timeupdate','waiting']) {
            document.addEventListener(type, e => {
              if (!e.target.matches?.('#bilibili-player video,#bilibili-player bwp-video')) return;
              mark(type);
              if (type === 'loadedmetadata') e.target.requestVideoFrameCallback?.(() => {
                mark('frame');
                marks.stateAtFrame = e.target.readyState;
              });
            }, true);
          }
          window.__biliProbe = () => {
            const page = performance.getEntriesByType('navigation')[0];
            const resources = performance.getEntriesByType('resource');
            const times = list => list.slice(0,6).map(e => [Math.round(e.startTime),Math.round(e.responseEnd)]);
            return {marks, documentResponse:Math.round(page?.responseStart), tasks,
              player:times(resources.filter(r => r.initiatorType === 'script' && /player/i.test(r.name))),
              media:times(resources.filter(r => /\.m4s|\.mp4|\.flv|\.m3u8/i.test(r.name))),
              playbackInfo:times(resources.filter(r => /\/playurl(?:\?|$)/i.test(r.name))),
              scripts:resources.filter(r => r.initiatorType === 'script').length};
          };
        })();
        """;
}
#endif
