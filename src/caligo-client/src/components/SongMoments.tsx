import { useGetMomentsQuery } from '../api/socialApi';
import { usePlayerClock } from '../contexts/PlayerContext';
import { passingMoment } from '../moments';

export const MomentDots = ({ contentId, duration }: { contentId: number; duration: number }) => {
  const { currentData: moments } = useGetMomentsQuery(contentId);
  const shown = (moments ?? []).filter(moment => moment.at <= duration);

  if (!duration || shown.length === 0) {
    return null;
  }

  return (
    <div className="moment-dots" aria-hidden="true">
      {shown.map(moment => (
        <span key={moment.commentId} style={{ left: `${(moment.at / duration) * 100}%` }} />
      ))}
    </div>
  );
};

export const MomentLine = ({ contentId, fallback }: { contentId: number; fallback: string }) => {
  const { time } = usePlayerClock();
  const { currentData: moments } = useGetMomentsQuery(contentId);
  const passing = passingMoment(moments, time);

  return passing
    ? <div className="np-album np-moment">“{passing.comment}” · {passing.author}</div>
    : <div className="np-album">{fallback}</div>;
};
