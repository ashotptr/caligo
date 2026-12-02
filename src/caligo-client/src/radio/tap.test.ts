import { describe, expect, it, vi } from 'vitest';
import { radioAnalyser, shareAnalyser, tapElement, unshareAnalyser, watchRadioAnalyser } from './tap';

const context = (): BaseAudioContext =>
  ({ createAnalyser: () => ({ fftSize: 2048, smoothingTimeConstant: 0 }) }) as unknown as BaseAudioContext;

describe('the shared radio analyser', () => {
  it('is announced when a player shares it, and only its owner can take it back', () => {
    const heard = vi.fn();
    const stop = watchRadioAnalyser(heard);

    const first = shareAnalyser(context());

    expect(radioAnalyser()).toBe(first);
    expect(first.fftSize).toBe(1024);

    const second = shareAnalyser(context());

    unshareAnalyser(first);
    expect(radioAnalyser()).toBe(second);

    unshareAnalyser(second);
    expect(radioAnalyser()).toBeNull();
    expect(heard).toHaveBeenCalledTimes(3);

    stop();
    unshareAnalyser(shareAnalyser(context()));
    expect(heard).toHaveBeenCalledTimes(3);
  });

  it('leaves the radio alone where the browser cannot copy its sound', () => {
    expect(tapElement(document.createElement('audio'))).toBeNull();
    expect(radioAnalyser()).toBeNull();
  });
});
