import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { apiError } from '../api/errors';
import { useGetPdfImportQuery, useStartPdfImportMutation } from '../api/pdfImportsApi';
import { useGetScreenshotStatusQuery } from '../api/screenshotsApi';

const PdfImport = () => {
  const { data: access } = useGetScreenshotStatusQuery();
  const [start, { isLoading: sending }] = useStartPdfImportMutation();
  const [importId, setImportId] = useState<number | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const navigate = useNavigate();
  const { data: job } = useGetPdfImportQuery(importId ?? 0, { skip: importId === null, pollingInterval: 2000 });

  useEffect(() => {
    if (!job || job.id !== importId) {
      return;
    }

    if (job.status === 'done' && job.postId !== null) {
      navigate(`/posts/${job.postId}/edit`);
    } else if (job.status === 'done' || job.status === 'failed') {
      setProblem(job.error ?? "This PDF couldn't be read.");
      setImportId(null);
    }
  }, [job, importId, navigate]);

  if (!access?.open) {
    return null;
  }

  const pick = async (file: File | undefined) => {
    if (!file) {
      return;
    }

    setProblem(null);

    try {
      setImportId((await start(file).unwrap()).id);
    } catch (err) {
      setProblem(apiError(err, "This PDF couldn't be sent."));
    }
  };

  const busy = sending || importId !== null;

  return (
    <>
      <div className="album-actions">
        <label className="btn-secondary file-button">
          Start from a PDF
          <input
            type="file"
            accept="application/pdf,.pdf"
            hidden
            disabled={busy}
            onChange={event => {
              void pick(event.target.files?.[0]);
              event.target.value = '';
            }}
          />
        </label>
        <span className="hint">A PDF of up to 20 pages becomes a draft you can edit.</span>
      </div>
      {busy && <p className="status-line">{job?.step ?? 'Sending the PDF...'}</p>}
      {problem && <p className="form-error">{problem}</p>}
    </>
  );
};

export default PdfImport;
