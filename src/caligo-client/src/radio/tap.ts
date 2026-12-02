type Listener = () => void;

let current: AnalyserNode | null = null;
const listeners = new Set<Listener>();

const announce = (): void => listeners.forEach(listener => listener());

export const radioAnalyser = (): AnalyserNode | null => current;

export const watchRadioAnalyser = (listener: Listener): (() => void) => {
  listeners.add(listener);

  return () => {
    listeners.delete(listener);
  };
};

export const shareAnalyser = (context: BaseAudioContext): AnalyserNode => {
  const analyser = context.createAnalyser();

  analyser.fftSize = 1024;
  analyser.smoothingTimeConstant = 0.8;
  current = analyser;
  announce();

  return analyser;
};

export const unshareAnalyser = (analyser: AnalyserNode | null): void => {
  if (analyser && analyser === current) {
    current = null;
    announce();
  }
};

interface Capturable extends HTMLMediaElement {
  captureStream?: () => MediaStream;
}

export interface ElementTap {
  close: () => void;
}

export const tapElement = (element: HTMLMediaElement): ElementTap | null => {
  const capturable = element as Capturable;

  if (typeof capturable.captureStream !== 'function' || typeof AudioContext === 'undefined') {
    return null;
  }

  try {
    const context = new AudioContext();
    const capture = capturable.captureStream();
    const analyser = shareAnalyser(context);
    let source: MediaStreamAudioSourceNode | null = null;

    const attach = (): void => {
      const track = capture.getAudioTracks().at(-1);

      if (track) {
        source?.disconnect();
        source = context.createMediaStreamSource(new MediaStream([track]));
        source.connect(analyser);
      }
    };

    capture.addEventListener('addtrack', attach);
    attach();
    context.resume().catch(() => undefined);

    return {
      close: () => {
        capture.removeEventListener('addtrack', attach);
        capture.getTracks().forEach(track => track.stop());
        source?.disconnect();
        unshareAnalyser(analyser);
        context.close().catch(() => undefined);
      }
    };
  } catch {
    return null;
  }
};
