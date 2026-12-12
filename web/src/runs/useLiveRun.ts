import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { keys } from '../api/hooks'
import type { Run, RunPoint, StepPoint } from '../api/types'
import { mergePoints } from './live'

/**
 * Live updates of one run over SignalR (FR-07): `RunPoint` appends to the cached series, `RunStatusChanged`
 * replaces the cached run. Connects only while `active`. After (re)joining, the history is fetched again and
 * merged, so nothing that happened while disconnected is missing (ADR-036). `connected` = updates are flowing;
 * while false the page polls instead.
 */
export function useLiveRun(runId: string, active: boolean) {
  const client = useQueryClient()
  const [steps, setSteps] = useState<StepPoint[]>([])
  const [connected, setConnected] = useState(false)

  useEffect(() => {
    if (!active) return
    let disposed = false
    const connection = new HubConnectionBuilder()
      .withUrl('/hubs/runs')
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build()

    connection.on('RunPoint', (id: string, point: RunPoint, stepPoints: StepPoint[]) => {
      if (id !== runId) return
      client.setQueryData<RunPoint[]>(keys.runSeries(runId), (old) => mergePoints(old ?? [], [point]))
      setSteps(stepPoints)
    })
    connection.on('RunStatusChanged', (run: Run) => {
      if (run.id !== runId) return
      client.setQueryData(keys.run(runId), run)
      void client.invalidateQueries({ queryKey: keys.projectRuns(run.projectId) })
    })

    // Group membership belongs to a connection: every reconnect must join again.
    const join = async () => {
      await connection.invoke('JoinRun', runId)
      if (disposed) return
      setConnected(true)
      await Promise.all([
        client.refetchQueries({ queryKey: keys.runSeries(runId), exact: true }),
        client.refetchQueries({ queryKey: keys.run(runId), exact: true }),
      ])
    }
    const lost = () => {
      if (!disposed) setConnected(false)
    }
    connection.onreconnecting(lost)
    connection.onclose(lost)
    connection.onreconnected(() => {
      join().catch(lost)
    })
    connection.start().then(join).catch(lost)

    return () => {
      disposed = true
      setConnected(false)
      void connection.stop()
    }
  }, [runId, active, client])

  return { steps, connected }
}
