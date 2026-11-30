(() => {
const css = `
.pg-model-settings .one { max-width:860px; }
.pg-model-settings .top2 { display:flex; gap:14px; align-items:center; flex-wrap:wrap; margin:14px 0; }
.pg-model-settings .top2 .seg { grid-template-columns:repeat(4,auto); }
.pg-model-settings .top2 .seg.two { grid-template-columns:repeat(2,auto); }
.pg-model-settings .state { display:flex; align-items:center; gap:10px; padding:12px 16px; margin-bottom:14px; }
.pg-model-settings .dot { width:9px; height:9px; border-radius:50%; background:var(--muted); } .pg-model-settings .dot.on { background:#3fb37f; }
.pg-model-settings .sec2 { padding:16px 18px; margin-bottom:14px; }
.pg-model-settings .sec2 h3 { margin:0 0 2px; font:600 11px Inter,sans-serif; letter-spacing:.08em; text-transform:uppercase; color:var(--muted); }
.pg-model-settings .sec2 .form2 { margin-top:12px; margin-bottom:0; }
.pg-model-settings .big { font:500 26px Newsreader,serif; float:right; margin-top:-4px; }
.pg-model-settings .big + * { clear:both; }
.pg-model-settings input[type=range] { width:100%; }
.pg-model-settings textarea { width:100%; min-height:90px; margin-top:10px; background:var(--main); border:1px solid var(--line); border-radius:8px; color:var(--text); padding:8px 10px; font:12.5px "JetBrains Mono",Consolas,monospace; resize:vertical; }
.pg-model-settings .head { display:flex; align-items:center; gap:10px; }
.pg-model-settings .head .spacer { flex:1; }
.pg-model-settings .gpu { position:sticky; top:34px; z-index:3; transition:box-shadow .2s; }
.pg-model-settings .gpu.stuck { box-shadow:0 10px 28px rgba(0,0,0,.35); border-color:var(--accent); } /* stays on screen once scrolled past */
.pg-model-settings .gpu .tot { float:right; text-align:right; margin-top:-6px; }
.pg-model-settings .gpu .tot b { display:block; font:500 26px Newsreader,serif; color:var(--gfit); }
.pg-model-settings .gpu .tot span { font-size:12px; color:var(--muted); }
.pg-model-settings .gpu .bar { clear:both; display:flex; height:8px; border-radius:6px; overflow:hidden; background:var(--main); border:1px solid var(--line); margin:14px 0 8px; }
.pg-model-settings .gpu .bar i { display:block; height:100%; transition:width .25s; }
.pg-model-settings .gpu .lg { display:flex; gap:16px; flex-wrap:wrap; font-size:12.5px; }
.pg-model-settings .gpu .lg span::before { content:""; display:inline-block; width:8px; height:8px; border-radius:50%; margin-right:6px; background:var(--c); }
`;
const W = {
  Lead:{ model:"Qwen3.5-4B", q:"Q4_K_M", ctx:32768, kv:"q8_0", gpu:"All (auto)", reason:"Medium", temp:0.6, topp:0.95, topk:20, minp:0.05, rep:1.0, loaded:true, prompt:"You are the lead engineer. Plan the work, then hand it to the Implementer." },
  Implementer:{ model:"Qwen2.5-Coder-3B", q:"Q6_K", ctx:16384, kv:"q8_0", gpu:"All (auto)", reason:"Off", temp:0.2, topp:0.9, topk:40, minp:0.05, rep:1.05, loaded:true, prompt:"You write the code the Lead asks for. Keep edits small." },
  Reviewer:{ model:"Phi-4-mini", q:"Q4_K_M", ctx:16384, kv:"f16", gpu:"24 layers", reason:"Low", temp:0.3, topp:0.95, topk:20, minp:0.05, rep:1.0, loaded:false, prompt:"You review the diff and list real problems only." },
  Voice:{ model:"Qwen3.5-4B", q:"Q4_K_M", ctx:8192, kv:"q8_0", gpu:"All (auto)", reason:"Off", temp:0.7, topp:0.95, topk:20, minp:0.05, rep:1.0, loaded:false, prompt:"Answer briefly, in plain spoken sentences." },
};
// ponytail: concept-only estimate; the app's VramEstimate does the real maths
const GPU_TOTAL = 15.9, WEIGHTS = { "Qwen3.5-4B":2.6, "Phi-4-mini":2.5, "Qwen2.5-Coder-3B":2.6 };
const KV_PER_32K = { f16:2.0, q8_0:1.1, q4_0:0.6 };
function gpuEst(w){ const weights = WEIGHTS[w.model] ?? 2.6, kv = +(KV_PER_32K[w.kv] * (w.ctx || 32768) / 32768).toFixed(1), compute = 0.9;
  return { weights, kv, compute, total:+(weights + kv + compute).toFixed(1) }; }
function gpuCard(w){ const e = gpuEst(w), pct = v => (100 * v / GPU_TOTAL).toFixed(1) + "%";
  const fit = e.total > GPU_TOTAL ? "#e5534b" : e.total > GPU_TOTAL * .8 ? "#e0a030" : "#3fb37f";
  return `<div class="tot" style="--gfit:${fit}"><b>${e.total} GB</b><span>of ${GPU_TOTAL} GB · whole model ${e.total} GB</span></div>
    <h3>GPU usage</h3><p class="note">${e.total > GPU_TOTAL ? "Too big for the GPU: part of the model will run on the CPU, which is much slower." : "Fits on the GPU."}</p>
    <div class="bar"><i style="width:${pct(e.weights)};background:#5b8def"></i><i style="width:${pct(e.kv)};background:#9b6bff"></i><i style="width:${pct(e.compute)};background:#e0a030"></i></div>
    <div class="lg"><span style="--c:#5b8def">Weights ${e.weights} GB</span><span style="--c:#9b6bff">KV cache ${e.kv} GB</span><span style="--c:#e0a030">Compute ${e.compute} GB</span></div>
    <p class="note" style="margin-top:8px">An estimate from the model file and these settings; the real use can differ by a few hundred MB.</p>`; }
const sel = (id, opts, v) => `<span class="inp"><select id="${id}">${opts.map(o => `<option${o === v ? " selected" : ""}>${o}</option>`).join("")}</select></span>`;
registerPage({ id:"model-settings", title:"Model Settings", nav:"Model Settings", css, status:"Model Settings · saving reloads the model",
render(root, ctx) {
root.innerHTML = `<div class="one">
  <h1>Model Settings</h1><p class="sub">The model each worker runs, its memory and sampling options. Saving reloads the model.</p>
  <div class="top2">
    <div><div class="lbl" style="margin:0 0 4px">Connection</div><div class="seg two" id="conn"><button class="on">Local</button><button>Remote PC</button></div></div>
    <div><div class="lbl" style="margin:0 0 4px">Target agent</div><div class="seg" id="wk">${Object.keys(W).map((k,i) => `<button${i ? "" : ' class="on"'}>${k}</button>`).join("")}</div></div>
  </div>
  <div id="body"></div>
</div>`;
const $ = s => root.querySelector(s); let cur = "Lead", adv = true;
function draw(){ const w = W[cur];
  $("#body").innerHTML = `
  <div class="card state"><span class="dot${w.loaded ? " on" : ""}"></span><b>${cur}</b><span class="note">${w.loaded ? w.model + " loaded · 3.1 GB VRAM" : "Not loaded"}</span><span class="spacer"></span>
    <button class="chip" id="presets" title="Save these options as a preset, or fill them from one">Presets ▾</button><button class="chip" id="revert">Revert</button>
    <button class="chip" id="lu">${w.loaded ? "Unload" : "Load"}</button><button class="primary sm" id="save">Save</button></div>
  <div class="card sec2"><h3>Model</h3><p class="note">The model this worker runs, its quantization and where it runs.</p>
    <div class="form2"><label class="f">Model${sel("m", ["Qwen3.5-4B","Phi-4-mini","Qwen2.5-Coder-3B","Use LEAD's model"], w.model)}<span class="note">Open the list for the installed models.</span></label>
      <label class="f">Favourite models${sel("fv", ["No favourites yet"], "")}<span class="note">Star models in the model list to list them here.</span></label>
      <label class="f">Quantization<b style="color:var(--text);font-weight:500">${w.q}</b><span class="note">Model source: runs on this computer.</span></label>
      <label class="f">API model${sel("am", ["No favourites yet"], "")}<span class="note">Star models on the Remote API page to list them here. <a class="link" id="gora">Use a Remote API…</a></span></label></div>
    <div class="srow" style="display:flex;justify-content:space-between;margin-top:12px"><div><b>Run on the primary PC</b><div class="note">Connect to a primary PC in Settings, Connections</div></div><input type="checkbox" class="sw"></div></div>
  <div class="card sec2 gpu" id="gpu">${gpuCard(w)}</div>
  <div class="card sec2"><h3>Context length</h3><span class="big" id="cv">${w.ctx.toLocaleString("en-US")}</span><p class="note">tokens configured</p>
    <input type="range" id="cr" min="0" max="131072" step="1024" value="${w.ctx}"><div class="slider"><div class="row"><span>Auto</span><span>131,072</span></div></div></div>
  <details class="fold card sec2"><summary>System prompt (workflow)</summary><p class="note">The instructions this worker follows in Code conversations and project runs.</p><textarea>${w.prompt}</textarea></details>
  <div class="card sec2"><div class="head"><h3>Settings</h3><span class="spacer"></span><span class="note">Advanced</span><input type="checkbox" class="sw" id="adv"${adv ? " checked" : ""}></div>
    <div class="form2"><label class="f">Temperature<span class="inp"><input value="${w.temp}"></span></label><label class="f">Top P<span class="inp"><input value="${w.topp}"></span></label>
      <label class="f">Top K<span class="inp"><input value="${w.topk}"></span></label><label class="f">Min P<span class="inp"><input value="${w.minp}"></span></label>
      <label class="f">Repetition penalty<span class="inp"><input value="${w.rep}"></span></label><label class="f">Reasoning budget${sel("rb", ["Off","Low","Medium","High","Unlimited"], w.reason)}</label></div>
    <p class="note" style="margin-top:10px">Sent with every request; top_k, min_p and repetition_penalty go in extra_body. The reasoning budget, its message and the chat template apply at the next model load.</p>
    ${adv ? `<div class="form2"><label class="f">KV cache${sel("kv", ["f16","q8_0","q4_0"], w.kv)}</label><label class="f">GPU layers${sel("gl", ["All (auto)","24 layers","12 layers","CPU only"], w.gpu)}</label>
      <label class="f">Batch size<span class="inp"><input value="2048"></span></label><label class="f">Threads<span class="inp"><input value="8"></span></label>
      <label class="f">Flash attention${sel("fa", ["Auto","On","Off"], "Auto")}</label><label class="f">Keep MoE experts on CPU${sel("moe", ["Off","On"], "Off")}</label></div>` : ""}</div>
  <div class="head"><button class="chip" id="rm">Remove worker</button><span class="spacer"></span></div>`;
  $("#cr").oninput = e => { w.ctx = +e.target.value || 0; $("#cv").textContent = w.ctx ? w.ctx.toLocaleString("en-US") : "Auto"; $("#gpu").innerHTML = gpuCard(w); };
  $("#m").onchange = e => { w.model = e.target.value; $("#gpu").innerHTML = gpuCard(w); };
  if ($("#kv")) $("#kv").onchange = e => { w.kv = e.target.value; $("#gpu").innerHTML = gpuCard(w); };
  $("#adv").onchange = e => { adv = e.target.checked; draw(); };
  $("#lu").onclick = () => { w.loaded = !w.loaded; ctx.toast(cur + (w.loaded ? " loading…" : " unloaded")); draw(); };
  $("#save").onclick = () => ctx.toast("Saved. Reloading " + cur + "'s model…");
  $("#revert").onclick = () => ctx.toast("Reverted to the saved settings");
  $("#presets").onclick = () => ctx.toast("Presets: Balanced, Fast, Long context");
  $("#gora").onclick = () => ctx.go("remote-api");
  $("#rm").onclick = () => ctx.toast("Remove worker (not in this concept)");
}
root.querySelectorAll("#wk button").forEach(b => b.onclick = () => { root.querySelectorAll("#wk button").forEach(x => x.classList.toggle("on", x === b)); cur = b.textContent; draw(); });
root.querySelectorAll("#conn button").forEach(b => b.onclick = () => { root.querySelectorAll("#conn button").forEach(x => x.classList.toggle("on", x === b)); });
draw();
// the GPU card sticks to the top once scrolled past; outline it while it floats
const scroller = document.getElementById("sh-page");
const onScroll = () => { const g = root.querySelector("#gpu"); if (g) g.classList.toggle("stuck", g.getBoundingClientRect().top <= scroller.getBoundingClientRect().top + 35 && scroller.scrollTop > 0); };
scroller.addEventListener("scroll", onScroll);
return () => scroller.removeEventListener("scroll", onScroll);
} });
})();
