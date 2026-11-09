import { RELAY_CODEC_H264, RELAY_HEADER_BYTES } from '../contracts/protocol';

/**
 * Decodes the WebSocket relay stream (used when WebRTC media cannot connect) with WebCodecs
 * and paints frames onto a canvas. Drops delta frames when the decoder falls behind and asks
 * for a key frame, so latency never builds up.
 */
export class RelayDecoder {
  private decoder: VideoDecoder | null = null;
  private codec: number | null = null;
  private waitingForKey = true;
  private ctx: CanvasRenderingContext2D | null;
  framesDecoded = 0;
  framesDropped = 0;
  width = 0;
  height = 0;

  constructor(private readonly canvas: HTMLCanvasElement, private readonly requestKeyFrame: () => void) {
    this.ctx = canvas.getContext('2d', { alpha: false, desynchronized: true });
  }

  static supported(): boolean {
    return typeof VideoDecoder !== 'undefined';
  }

  static async supportedCodecs(): Promise<string[]> {
    if (!RelayDecoder.supported()) return [];
    const out: string[] = [];
    for (const [name, codec] of [['h264', 'avc1.42E01F'], ['vp8', 'vp8']] as const) {
      try {
        const r = await VideoDecoder.isConfigSupported({ codec, optimizeForLatency: true });
        if (r.supported) out.push(name);
      } catch {
        /* unsupported */
      }
    }
    return out;
  }

  push(data: ArrayBuffer): void {
    const view = new DataView(data);
    if (data.byteLength <= RELAY_HEADER_BYTES || view.getUint8(0) !== 1) return;
    const codec = view.getUint8(1);
    const key = (view.getUint8(2) & 1) === 1;
    const timestamp = Number(view.getBigInt64(4, true));
    const payload = new Uint8Array(data, RELAY_HEADER_BYTES);

    if (this.codec !== codec || !this.decoder || this.decoder.state === 'closed') this.configure(codec);
    const d = this.decoder!;
    if (this.waitingForKey && !key) {
      this.framesDropped++;
      return;
    }
    if (d.decodeQueueSize > 3 && !key) {
      // Behind: skip to the next key frame instead of queueing.
      this.framesDropped++;
      this.waitingForKey = true;
      this.requestKeyFrame();
      return;
    }
    this.waitingForKey = false;
    try {
      d.decode(new EncodedVideoChunk({ type: key ? 'key' : 'delta', timestamp, data: payload }));
    } catch {
      this.reset();
    }
  }

  private configure(codec: number): void {
    this.decoder?.close();
    this.codec = codec;
    this.waitingForKey = true;
    this.decoder = new VideoDecoder({
      output: (frame) => {
        if (this.canvas.width !== frame.displayWidth || this.canvas.height !== frame.displayHeight) {
          this.canvas.width = frame.displayWidth;
          this.canvas.height = frame.displayHeight;
        }
        this.width = frame.displayWidth;
        this.height = frame.displayHeight;
        this.ctx?.drawImage(frame, 0, 0);
        frame.close();
        this.framesDecoded++;
      },
      error: () => this.reset(),
    });
    // No "description": H.264 arrives in Annex B form, which WebCodecs accepts directly.
    this.decoder.configure({ codec: codec === RELAY_CODEC_H264 ? 'avc1.42E01F' : 'vp8', optimizeForLatency: true });
    this.requestKeyFrame();
  }

  private reset(): void {
    try {
      this.decoder?.close();
    } catch {
      /* already closed */
    }
    this.decoder = null;
    this.codec = null;
    this.waitingForKey = true;
    this.requestKeyFrame();
  }

  close(): void {
    try {
      this.decoder?.close();
    } catch {
      /* ignore */
    }
    this.decoder = null;
  }
}
