import type { RunReport } from '../api/types'
import { DownloadIcon, PrintIcon } from '../components/icons'
import { Button } from '../components/ui'
import { downloadText, reportFileName, reportMarkdown, type ExportedRun } from './exportReport'

/** F-23: PDF is the browser's own "Save as PDF"; index.css has the print styles. */
export function ExportButtons({ run, report }: { run: ExportedRun; report: RunReport }) {
  return (
    <div className="flex flex-wrap items-center gap-2 print:hidden">
      <Button variant="ghost" onClick={() => downloadText(reportFileName(run), reportMarkdown(run, report))}><DownloadIcon />Download Markdown</Button>
      <Button variant="ghost" onClick={() => window.print()}><PrintIcon />Print / save as PDF</Button>
    </div>
  )
}
