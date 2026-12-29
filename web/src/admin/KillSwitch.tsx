import { errorMessage } from '../components/format'
import { StopIcon } from '../components/icons'
import { Button } from '../components/ui'
import { useKillSwitch, useSetKillSwitch } from './hooks'

/** FR-12 AC4: stops every run on the platform and refuses new ones until it is switched off. For admins, on every page. */
export function KillSwitch() {
  const state = useKillSwitch()
  const set = useSetKillSwitch()
  const on = state.data?.enabled

  return (
    <>
      {set.isError ? <span role="alert" className="max-w-64 text-xs text-fail">{errorMessage(set.error)}</span> : null}
      {on ? (
        <>
          <span role="status" className="w-full text-xs font-medium text-fail sm:w-auto">
            All traffic is stopped
          </span>
          <Button
            variant="secondary"
            disabled={set.isPending}
            onClick={() => {
              if (window.confirm('Allow runs again? Everyone can start new ones. Stopped runs do not resume.')) set.mutate(false)
            }}
          >
            Allow traffic
          </Button>
        </>
      ) : (
        // Also offered while the state is unknown: in an emergency it has to work even if reading it failed.
        <Button
          variant="danger"
          disabled={set.isPending}
          onClick={() => {
            if (window.confirm('Stop all traffic? Every active run of every user is stopped, and nobody can start a new one until you allow it.')) set.mutate(true)
          }}
        >
          <StopIcon />
          Stop all traffic
        </Button>
      )}
    </>
  )
}
