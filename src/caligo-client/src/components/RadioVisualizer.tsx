import { useEffect, useRef, useSyncExternalStore } from 'react';
import { radioAnalyser, watchRadioAnalyser } from '../radio/tap';

const LOW_BIN = 1;
const HIGH_SHARE = 0.75;
const STEP_PX = 2;

const RadioVisualizer = () => {
  const analyser = useSyncExternalStore(watchRadioAnalyser, radioAnalyser);
  const canvas = useRef<HTMLCanvasElement>(null);

  useEffect(() => {
    const element = canvas.current;
    const pen = element?.getContext('2d');

    if (!element || !pen) {
      return;
    }

    const live = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ? null : analyser;
    const bins = new Uint8Array(live?.frequencyBinCount ?? 0);
    const high = Math.max(LOW_BIN + 1, Math.floor(bins.length * HIGH_SHARE));
    const colour = getComputedStyle(element).color;
    let frame = 0;

    const draw = (): void => {
      const ratio = window.devicePixelRatio || 1;
      const width = element.clientWidth;
      const height = element.clientHeight;

      if (element.width !== Math.round(width * ratio) || element.height !== Math.round(height * ratio)) {
        element.width = Math.round(width * ratio);
        element.height = Math.round(height * ratio);
      }

      live?.getByteFrequencyData(bins);

      pen.setTransform(ratio, 0, 0, ratio, 0, 0);
      pen.clearRect(0, 0, width, height);
      pen.strokeStyle = colour;
      pen.lineWidth = 1;
      pen.beginPath();

      for (let x = 0; x <= width; x += STEP_PX) {
        const position = Math.min(high, LOW_BIN * (high / LOW_BIN) ** (x / Math.max(width, 1)));
        const below = Math.floor(position);
        const share = position - below;
        const level = live ? (bins[below] * (1 - share) + bins[Math.min(high, below + 1)] * share) / 255 : 0;
        const y = height - 0.5 - level * (height - 2);

        if (x === 0) {
          pen.moveTo(x, y);
        } else {
          pen.lineTo(x, y);
        }
      }

      pen.stroke();

      if (live) {
        frame = window.requestAnimationFrame(draw);
      }
    };

    draw();

    return () => window.cancelAnimationFrame(frame);
  }, [analyser]);

  return <canvas ref={canvas} className="radio-visualizer" aria-hidden="true" />;
};

export default RadioVisualizer;
