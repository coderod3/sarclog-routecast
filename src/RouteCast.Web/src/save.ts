import { useState } from 'react'
import { displayError } from './api'

export function useSave(done: (message: string) => void) {
  const [error, fail] = useState('')
  const [busy, wait] = useState(false)
  return {
    error, busy,
    run: async (work: () => Promise<unknown>, message: string) => {
      wait(true)
      fail('')
      try {
        await work()
        done(message)
      } catch (e) {
        fail(displayError(e))
      } finally {
        wait(false)
      }
    },
  }
}
