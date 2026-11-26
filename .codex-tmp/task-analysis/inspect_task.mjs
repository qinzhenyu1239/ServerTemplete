import { FileBlob, SpreadsheetFile } from "@oai/artifact-tool";

const path = "D:/apk/TowerDefence/Assets/Luban/Template/Datas/Task.xlsx";
const workbook = await SpreadsheetFile.importXlsx(await FileBlob.load(path));
console.log((await workbook.inspect({
  kind: "workbook,sheet,table",
  maxChars: 12000,
  tableMaxRows: 15,
  tableMaxCols: 20,
  tableMaxCellChars: 120,
})).ndjson);

for (let i = 0; i < workbook.worksheets.items.length; i += 1) {
  const sheet = workbook.worksheets.getItemAt(i);
  const used = sheet.getUsedRange();
  if (!used) continue;
  console.log(JSON.stringify({ sheet: sheet.name, address: used.address, rows: used.values.length, cols: used.values[0]?.length ?? 0 }));
  console.log((await workbook.inspect({
    kind: "table",
    sheetId: sheet.name,
    range: used.address,
    include: "values,formulas",
    tableMaxRows: 12,
    tableMaxCols: 20,
    maxChars: 10000,
  })).ndjson);
}
