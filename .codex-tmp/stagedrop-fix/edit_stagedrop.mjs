import fs from "node:fs/promises";
import { FileBlob, SpreadsheetFile } from "@oai/artifact-tool";

const [mode = "inspect"] = process.argv.slice(2);
const sourcePath = "D:/BaiduNetdiskDownload/CSharpGame_js/CSharpGameServer/Excels/Stagedrop.xlsx";
const outputPath = "D:/BaiduNetdiskDownload/CSharpGame_js/CSharpGameServer/.codex-tmp/stagedrop-fix/Stagedrop.updated.xlsx";
const previewPath = `D:/BaiduNetdiskDownload/CSharpGame_js/CSharpGameServer/.codex-tmp/stagedrop-fix/Stagedrop.${mode}.png`;

const input = await FileBlob.load(sourcePath);
const workbook = await SpreadsheetFile.importXlsx(input);
const sheet = workbook.worksheets.getItemAt(0);
const usedRange = sheet.getUsedRange();
const values = usedRange.values;

console.log((await workbook.inspect({
  kind: "workbook,sheet,table",
  maxChars: 4000,
  tableMaxRows: 8,
  tableMaxCols: 8,
})).ndjson);

const headerRowIndex = values.findIndex((row) => row.includes("WaveID"));
if (headerRowIndex < 0) {
  throw new Error("WaveID header was not found in Stagedrop.xlsx");
}

const headers = values[headerRowIndex];
const idColumnIndex = headers.indexOf("ID");
const stageColumnIndex = headers.indexOf("Stage_ID");
const waveColumnIndex = headers.indexOf("WaveID");
const dataRowIndex = values.findIndex((row, index) =>
  index > headerRowIndex && Number(row[idColumnIndex]) === 1 && Number(row[stageColumnIndex]) === 1
);
if (dataRowIndex < 0) {
  throw new Error("Stage 1's first drop row was not found in Stagedrop.xlsx");
}

const targetCell = sheet.getCell(dataRowIndex, waveColumnIndex);
console.log(JSON.stringify({
  sheet: sheet.name,
  headerRow: headerRowIndex + 1,
  dataRow: dataRowIndex + 1,
  targetColumn: waveColumnIndex + 1,
  currentWaveId: targetCell.values[0][0],
}));

if (mode === "edit") {
  if (Number(targetCell.values[0][0]) !== 0) {
    throw new Error(`Expected the first stage WaveID to be 0, got ${targetCell.values[0][0]}`);
  }
  targetCell.values = [[1]];
  workbook.recalculate();

  const check = await workbook.inspect({
    kind: "table",
    sheetId: sheet.name,
    range: `A1:E8`,
    include: "values,formulas",
    tableMaxRows: 8,
    tableMaxCols: 5,
    maxChars: 4000,
  });
  console.log(check.ndjson);

  const errors = await workbook.inspect({
    kind: "match",
    searchTerm: "#REF!|#DIV/0!|#VALUE!|#NAME\\?|#N/A|#NUM!|#NULL!|#SPILL!|#CALC!",
    options: { useRegex: true, maxResults: 100 },
    summary: "final formula error scan",
  });
  console.log(errors.ndjson);

  const output = await SpreadsheetFile.exportXlsx(workbook);
  await output.save(outputPath);

  const verifiedInput = await FileBlob.load(outputPath);
  const verifiedWorkbook = await SpreadsheetFile.importXlsx(verifiedInput);
  const verifiedSheet = verifiedWorkbook.worksheets.getItemAt(0);
  const verifiedValues = verifiedSheet.getUsedRange().values;
  const differences = [];
  for (let row = 0; row < values.length; row += 1) {
    for (let column = 0; column < values[row].length; column += 1) {
      const before = values[row][column];
      const after = verifiedValues[row][column];
      if (before !== after) {
        differences.push({ row: row + 1, column: column + 1, before, after });
      }
    }
  }
  if (differences.length !== 1 || differences[0].row !== dataRowIndex + 1 ||
      differences[0].column !== waveColumnIndex + 1 || Number(differences[0].after) !== 1) {
    throw new Error(`Unexpected workbook differences: ${JSON.stringify(differences)}`);
  }
  console.log(JSON.stringify({ verifiedDifferences: differences }));
}

const preview = await workbook.render({
  sheetName: sheet.name,
  range: "A1:E8",
  scale: 2,
  format: "png",
});
await fs.writeFile(previewPath, new Uint8Array(await preview.arrayBuffer()));
console.log(JSON.stringify({ previewPath, outputPath: mode === "edit" ? outputPath : null }));
