// The recorder's tap (dictate.js): the microphone's samples in blocks of 2048 to the page. A file, not a blob: URL, so the
// page's CSP (scripts from 'self' only) lets it load.
registerProcessor('ao-tap', class extends AudioWorkletProcessor {
  constructor() { super(); this.buf = new Float32Array(2048); this.n = 0; }
  process(inputs) {
    const ch = inputs[0][0];
    if (ch) for (let i = 0; i < ch.length; i++) {
      this.buf[this.n++] = ch[i];
      if (this.n === this.buf.length) { this.port.postMessage(this.buf); this.buf = new Float32Array(2048); this.n = 0; }
    }
    return true;
  }
});
