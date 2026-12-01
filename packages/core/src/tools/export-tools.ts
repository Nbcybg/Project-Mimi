import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { z } from 'zod';
import { toolFileOutput } from '@mimi/shared';
import { resolveAllowedPath } from '@mimi/pc-agent';
import { buildZip } from '../zip.ts';
import { defineTool, type ToolDefinition } from './registry.ts';

const require = createRequire(import.meta.url);
/** The Thai font shipped with the app, so PDFs render Thai without the user installing anything. */
const THAI_FONT = require.resolve('@fontsource/noto-sans-thai/files/noto-sans-thai-thai-400-normal.woff');

const XML_ESCAPES: Record<string, string> = { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' };
const xml = (text: string) => text.replace(/[&<>"]/g, (char) => XML_ESCAPES[char]!);

/** `**bold**`, `*italic*` and `code` inline, as Word runs. */
function docxRuns(paragraph: string): string {
  const pattern = /(\*\*[^*]+\*\*|\*[^*]+\*|`[^`]+`)/g;
  const parts = paragraph.split(pattern).filter((part) => part !== undefined);
  return parts
    .map((part) => {
      if (part.startsWith('**') && part.endsWith('**')) {
        const runs = docxRuns(part.slice(2, -2)).replace(/<w:r>(.*?)<\/w:r>/g, '<w:r><w:rPr><w:b/></w:rPr>$1</w:r>');
        return runs;
      }
      if (part.startsWith('*') && part.endsWith('*') && part.length > 2) return `<w:r><w:rPr><w:i/></w:rPr><w:t xml:space="preserve">${xml(part.slice(1, -1))}</w:t></w:r>`;
      if (part.startsWith('`') && part.endsWith('`') && part.length > 2) return `<w:r><w:rPr><w:rFonts w:ascii="Consolas" w:hAnsi="Consolas"/></w:rPr><w:t xml:space="preserve">${xml(part.slice(1, -1))}</w:t></w:r>`;
      if (part === '') return '';
      return `<w:r><w:t xml:space="preserve">${xml(part)}</w:t></w:r>`;
    })
    .join('');
}

/** Renders the simple markdown the agents write: `#` headings, `-` lists, `**bold**`, `*italic*`, `code`. */
interface StyledLine {
  kind: 'heading' | 'paragraph' | 'bullet';
  text: string;
}
export function styleLines(markdown: string): StyledLine[] {
  return markdown
    .replace(/\r\n?/g, '\n')
    .split('\n')
    .map((line) => {
      if (/^#{1,3}\s+/.test(line)) return { kind: 'heading' as const, text: line.replace(/^#{1,3}\s+/, '') };
      if (/^[-*]\s+/.test(line)) return { kind: 'bullet' as const, text: line.replace(/^[-*]\s+/, '') };
      return { kind: 'paragraph' as const, text: line };
    })
    .filter((line) => line.text.trim() !== '');
}

/** One blank page of OOXML, with the document body filled in. */
function docxXml(lines: StyledLine[]): string {
  const body = lines
    .map((line) => {
      if (line.kind === 'heading') {
        return `<w:p><w:pPr><w:spacing w:before="240" w:after="120"/></w:pPr><w:r><w:rPr><w:b/><w:sz w:val="32"/></w:rPr><w:t xml:space="preserve">${xml(line.text)}</w:t></w:r></w:p>`;
      }
      const indent = line.kind === 'bullet' ? '<w:ind w:left="360" w:hanging="360"/>' : '';
      const bullet = line.kind === 'bullet' ? '<w:r><w:t xml:space="preserve">•\t</w:t></w:r>' : '';
      return `<w:p><w:pPr>${indent}<w:spacing w:after="80"/></w:pPr>${bullet}${docxRuns(line.text)}</w:p>`;
    })
    .join('');
  return `<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
  <w:body>${body}<w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1440" w:right="1440" w:bottom="1440" w:left="1440"/></w:sectPr></w:body>
</w:document>`;
}

/** Builds a .docx file from the given markdown text. */
export function buildDocx(markdown: string): Buffer {
  const lines = styleLines(markdown);
  return buildZip(
    new Map(
      Object.entries({
        '[Content_Types].xml': `<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
  <Default Extension="xml" ContentType="application/xml"/>
  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
</Types>`,
        '_rels/.rels': `<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
</Relationships>`,
        'word/document.xml': docxXml(lines),
      }).map(([name, content]) => [name, Buffer.from(content, 'utf8')] as [string, Buffer]),
    ),
  );
}

/** Builds a .pdf file from the given markdown text (Thai and Latin). */
export async function buildPdf(markdown: string): Promise<Buffer> {
  const PDFDocument = (await import('pdfkit')).default;
  const doc = new PDFDocument({ size: 'A4', margins: { top: 56, bottom: 56, left: 56, right: 56 }, info: { Title: 'Mimi export' } });
  doc.registerFont('sans', THAI_FONT);
  doc.font('sans');
  const chunks: Buffer[] = [];
  doc.on('data', (chunk: Buffer) => chunks.push(chunk));
  const done = new Promise<void>((resolve) => doc.on('end', resolve));
  for (const line of styleLines(markdown)) {
    switch (line.kind) {
      case 'heading':
        doc.moveDown(0.5).fontSize(17).text(line.text, { characterSpacing: 0 }).moveDown(0.2);
        break;
      case 'bullet':
        doc.fontSize(11.5).text(`•  ${line.text}`, { indent: 18, paragraphGap: 4 });
        break;
      default:
        doc.fontSize(11.5).text(line.text, { paragraphGap: 5 });
    }
  }
  doc.end();
  await done;
  return Buffer.concat(chunks);
}

export interface ExportToolDeps {
  /** The folder exports are written into; the tool writes only here. */
  workDir: string;
}

/**
 * `export_document`: the answer as a real file the user can hand over — Word (.docx) or
 * PDF — saved into the working folder and attached to the chat for download.
 */
export function createExportTools(deps: ExportToolDeps): ToolDefinition<any>[] {
  const exportTool = defineTool({
    name: 'export_document',
    description:
      'Export text the agent wrote as a real file: a Word document (.docx) or a PDF, in Thai and English. Supports simple formatting: lines starting with # or ## become headings, lines starting with - become bullets, **bold**, *italic* and `code`. The file is saved in the working folder and attached to the chat.',
    risk: 'write',
    target: 'core',
    inputSchema: z.object({
      filename: z.string().min(1).describe('File name ending in .docx or .pdf, e.g. report.docx'),
      content: z.string().min(1).describe('The full document text (markdown)'),
    }),
    summarize: (input) => `Export ${input.filename}`,
    async execute(input, context) {
      const name = path.basename(input.filename.trim());
      if (!/\.(docx|pdf)$/i.test(name)) throw new Error('The file name must end in .docx or .pdf.');
      const kind = name.toLowerCase().endsWith('.pdf') ? 'pdf' : 'docx';
      const bytes = kind === 'pdf' ? await buildPdf(input.content) : buildDocx(input.content);
      // The caller's working folder (a private agent's own), checked like any other write.
      const folders = context.allowedDirs.length > 0 ? context.allowedDirs : [deps.workDir];
      const target = resolveAllowedPath(name, folders);
      fs.writeFileSync(target, bytes);
      const mime = kind === 'pdf' ? 'application/pdf' : 'application/vnd.openxmlformats-officedocument.wordprocessingml.document';
      return toolFileOutput({ name, mime, data: bytes.toString('base64') });
    },
  });
  return [exportTool as ToolDefinition];
}
