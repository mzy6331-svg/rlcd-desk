class PcmRecorder extends AudioWorkletProcessor {
  constructor(){super();this.chunk=new Int16Array(320);this.used=0;}
  process(inputs){const samples=inputs[0]?.[0];if(samples)for(const sample of samples){this.chunk[this.used++]=Math.round(Math.max(-1,Math.min(1,sample))*32767);if(this.used===320){this.port.postMessage(this.chunk.buffer,[this.chunk.buffer]);this.chunk=new Int16Array(320);this.used=0;}}return true;}
}
registerProcessor('pcm-recorder',PcmRecorder);
