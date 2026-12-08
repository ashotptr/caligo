import { caligoApi } from '../store/api';

export interface PdfImport {
  id: number;
  status: 'waiting' | 'reading' | 'writing' | 'done' | 'failed';
  step: string | null;
  pages: number;
  textPages: number;
  scannedPages: number;
  dropped: number;
  error: string | null;
  postId: number | null;
}

export const pdfImportsApi = caligoApi.injectEndpoints({
  endpoints: build => ({
    startPdfImport: build.mutation<PdfImport, File>({
      query: file => {
        const form = new FormData();
        form.append('file', file);

        return { url: '/api/pdf-imports', method: 'POST', data: form };
      }
    }),

    getPdfImport: build.query<PdfImport, number>({
      query: id => `/api/pdf-imports/${id}`
    })
  })
});

export const { useStartPdfImportMutation, useGetPdfImportQuery } = pdfImportsApi;
