import { renderHook, act, waitFor } from '@testing-library/react'
import { describe, it, expect, vi, afterEach } from 'vitest'
import { useJobPromotion } from '../../src/hooks/useJobPromotion'
import type { VideoResponse } from '../../src/api/videoApi'

const mockPromotedVideo: VideoResponse = {
  id: 'promoted-1',
  fileName: 'clip_cut.mp4',
  contentType: 'video/mp4',
  sizeBytes: 2048,
  durationSeconds: 12,
  resolution: { width: 1280, height: 720 },
  codec: 'h264',
  status: 'Ready',
  createdAt: '2026-12-13T12:00:00Z',
}

describe('useJobPromotion', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('auto-saves when ready and reuses the cached video without duplicate POST on promoteToWorkspace', async () => {
    const fetchMock = vi.fn().mockResolvedValue({
      ok: true,
      status: 201,
      json: () => Promise.resolve(mockPromotedVideo),
    })
    vi.stubGlobal('fetch', fetchMock)

    const onSavedVideoAdded = vi.fn()
    const onUseInWorkspace = vi.fn()

    const { result } = renderHook(() =>
      useJobPromotion({
        jobType: 'cut',
        jobId: 'job-1',
        isReady: true,
        autoSave: true,
        onSavedVideoAdded,
        onUseInWorkspace,
      })
    )

    await waitFor(() => {
      expect(result.current.isAutoSaved).toBe(true)
    })

    expect(fetchMock).toHaveBeenCalledTimes(1)
    expect(onSavedVideoAdded).toHaveBeenCalledWith(mockPromotedVideo)

    await act(async () => {
      await result.current.promoteToWorkspace()
    })

    expect(fetchMock).toHaveBeenCalledTimes(1)
    expect(onUseInWorkspace).toHaveBeenCalledWith(mockPromotedVideo)
  })

  it('promotes on demand when autoSave is false', async () => {
    const fetchMock = vi.fn().mockResolvedValue({
      ok: true,
      status: 201,
      json: () => Promise.resolve(mockPromotedVideo),
    })
    vi.stubGlobal('fetch', fetchMock)

    const onUseInWorkspace = vi.fn()

    const { result } = renderHook(() =>
      useJobPromotion({
        jobType: 'compression',
        jobId: 'comp-1',
        isReady: true,
        autoSave: false,
        onUseInWorkspace,
      })
    )

    expect(fetchMock).not.toHaveBeenCalled()

    await act(async () => {
      await result.current.promoteToWorkspace()
    })

    expect(fetchMock).toHaveBeenCalledTimes(1)
    expect(onUseInWorkspace).toHaveBeenCalledWith(mockPromotedVideo)
  })
})
