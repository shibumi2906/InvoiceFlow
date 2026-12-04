import { useEffect, useRef, useState } from "react";
import type { PDFDocumentProxy, PDFDocumentLoadingTask, RenderTask } from "pdfjs-dist";
import workerUrl from "pdfjs-dist/build/pdf.worker.min.mjs?url";
import { originalUrl } from "./ui";

export function OriginalPreview({ id, file }: { id: string; file: { name: string; contentType: string } }) {
  const url = originalUrl(id);
  if (file.contentType === "application/pdf") return <PdfPreview url={url} />;
  return <img className="image-preview" src={url} alt={`Original: ${file.name}`} />;
}

function PdfPreview({ url }: { url: string }) {
  const [document, setDocument] = useState<PDFDocumentProxy | null>(null);
  const [page, setPage] = useState(1);
  const [error, setError] = useState(false);
  const [painted, setPainted] = useState(false);
  const canvas = useRef<HTMLCanvasElement>(null);

  useEffect(() => {
    let active = true;
    let task: PDFDocumentLoadingTask | undefined;
    setDocument(null);
    setError(false);
    setPage(1);

    async function load() {
      try {
        const pdf = await import("pdfjs-dist");
        if (!active) return;
        pdf.GlobalWorkerOptions.workerSrc = workerUrl;
        task = pdf.getDocument({
          url, enableXfa: false,
          cMapUrl: "/pdf-assets/cmaps/", cMapPacked: true,
          standardFontDataUrl: "/pdf-assets/standard_fonts/",
          wasmUrl: "/pdf-assets/wasm/", iccUrl: "/pdf-assets/iccs/",
        });
        const loaded = await task.promise;
        if (active) setDocument(loaded);
      } catch {
        if (active) setError(true);
      }
    }

    void load();
    return () => {
      active = false;
      if (task) void task.destroy().catch(() => {});
    };
  }, [url]);

  useEffect(() => {
    if (!document) return;
    const pdf = document;
    let active = true;
    let render: RenderTask | undefined;
    setPainted(false);
    setError(false);

    async function paint() {
      try {
        const originalPage = await pdf.getPage(page);
        const element = canvas.current;
        if (!active || !element) return;
        const original = originalPage.getViewport({ scale: 1 });
        const viewport = originalPage.getViewport({ scale: Math.min(2, 1500 / Math.max(original.width, original.height)) });
        element.width = Math.ceil(viewport.width);
        element.height = Math.ceil(viewport.height);
        render = originalPage.render({ canvas: element, viewport });
        await render.promise;
        if (active) setPainted(true);
      } catch {
        if (active) setError(true);
      }
    }

    void paint();
    return () => { active = false; render?.cancel(); };
  }, [document, page]);

  return <div className="pdf-preview">
    {document && <div className="preview-controls">
      <button type="button" className="secondary small" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous page</button>
      <span aria-live="polite">Page {page} of {document.numPages}</span>
      <button type="button" className="secondary small" disabled={page >= document.numPages} onClick={() => setPage(page + 1)}>Next page</button>
    </div>}
    {error ? <p className="empty" role="alert">Preview unavailable. Use Download original to open the file.</p>
      : !painted ? <p className="empty" role="status">Loading PDF preview…</p> : null}
    <canvas ref={canvas} hidden={!painted || error} role="img" aria-label={`Original PDF page ${page}`} />
  </div>;
}
