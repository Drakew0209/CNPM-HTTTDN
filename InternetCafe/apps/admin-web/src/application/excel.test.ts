import { expect, it } from 'vitest';
import { createExcelWorkbook } from './excel';

it('writes an XLSX worksheet with numeric amounts and escaped literal text', async () => {
  const workbook = createExcelWorkbook([['Hóa đơn', 'Số tiền'], ['=Tên <khách> & bạn', 35000]]);
  const bytes = await workbook.arrayBuffer();
  const view = new DataView(bytes);
  const decoder = new TextDecoder();
  let offset = 0;
  const parts = new Map<string, string>();
  while (view.getUint32(offset, true) === 0x04034b50) {
    const length = view.getUint32(offset + 18, true);
    const nameLength = view.getUint16(offset + 26, true);
    const nameStart = offset + 30;
    const dataStart = nameStart + nameLength;
    parts.set(decoder.decode(bytes.slice(nameStart, dataStart)), decoder.decode(bytes.slice(dataStart, dataStart + length)));
    offset = dataStart + length;
  }
  expect(view.getUint32(bytes.byteLength - 22, true)).toBe(0x06054b50);
  expect(parts.get('xl/_rels/workbook.xml.rels')).toContain('worksheets/sheet1.xml');
  expect(parts.get('xl/worksheets/sheet1.xml')).toContain(
    '<c t="inlineStr"><is><t xml:space="preserve">=Tên &lt;khách&gt; &amp; bạn</t></is></c><c><v>35000</v></c>',
  );
});
