import { useState, useEffect, useRef, useCallback } from 'react'
import { promoteJobOutput, type PromoteJobType, type VideoResponse } from '../api/videoApi'
import { toErrorPayload } from '../api/apiError'
import { useToast } from './useToast'

interface UseJobPromotionOptions {
  jobType: PromoteJobType
  jobId: string | null
  isReady: boolean
  autoSave?: boolean
  onSavedVideoAdded?: (video: VideoResponse) => void
  onUseInWorkspace?: (video: VideoResponse) => void
}

interface UseJobPromotionResult {
  isPromoting: boolean
  isAutoSaved: boolean
  promoteToWorkspace: () => Promise<void>
}

/**
 * Handles promoting a completed job output into a session Video,
 * optionally auto-saving it to the user's Saved Videos list on completion
 * and reusing the promoted record when "Use in Workspace" is clicked.
 */
export function useJobPromotion({
  jobType,
  jobId,
  isReady,
  autoSave = false,
  onSavedVideoAdded,
  onUseInWorkspace,
}: UseJobPromotionOptions): UseJobPromotionResult {
  const [isPromoting, setIsPromoting] = useState(false)
  const [promotedJobId, setPromotedJobId] = useState<string | null>(null)
  const promotedMapRef = useRef(new Map<string, VideoResponse>())
  const inFlightMapRef = useRef(new Map<string, Promise<VideoResponse>>())
  const { showError } = useToast()

  const ensurePromoted = useCallback(
    (targetId: string): Promise<VideoResponse> => {
      const cached = promotedMapRef.current.get(targetId)
      if (cached) {
        return Promise.resolve(cached)
      }

      const existing = inFlightMapRef.current.get(targetId)
      if (existing) {
        return existing
      }

      const request = promoteJobOutput(jobType, targetId)
        .then((video) => {
          promotedMapRef.current.set(targetId, video)
          setPromotedJobId(targetId)
          onSavedVideoAdded?.(video)
          return video
        })
        .finally(() => {
          inFlightMapRef.current.delete(targetId)
        })

      inFlightMapRef.current.set(targetId, request)
      return request
    },
    [jobType, onSavedVideoAdded]
  )

  useEffect(() => {
    if (!autoSave || !isReady || !jobId) return
    if (promotedMapRef.current.has(jobId) || inFlightMapRef.current.has(jobId)) return

    void ensurePromoted(jobId).catch(() => {
      // Non-fatal: user can still click "Use in Workspace" to retry promotion on demand
    })
  }, [autoSave, isReady, jobId, ensurePromoted])

  const promoteToWorkspace = useCallback(async () => {
    if (!jobId || isPromoting) return
    setIsPromoting(true)
    try {
      const promoted = await ensurePromoted(jobId)
      onUseInWorkspace?.(promoted)
    } catch (err: unknown) {
      showError(toErrorPayload(err, 'Failed to load output into workspace'))
    } finally {
      setIsPromoting(false)
    }
  }, [jobId, isPromoting, ensurePromoted, onUseInWorkspace, showError])

  const isAutoSaved = Boolean(jobId && promotedJobId === jobId)

  return { isPromoting, isAutoSaved, promoteToWorkspace }
}
