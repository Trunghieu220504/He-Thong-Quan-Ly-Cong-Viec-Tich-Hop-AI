// @vitest-environment jsdom
import { act, createElement } from 'react'
import { createRoot } from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { expect, it } from 'vitest'
import { ProjectBoardPage } from './ProjectBoardPage.tsx'

it('discards legacy columns while preserving collapse preferences for supported statuses', async () => {
  globalThis.IS_REACT_ACT_ENVIRONMENT = true
  const key = 'pmai_board_cols_p'
  localStorage.setItem(key, JSON.stringify([
    { id: 'InReview' }, { id: 'custom', title: 'QA' }, { id: 'Done', isCollapsed: true },
  ]))
  const host = document.createElement('div')
  const root = createRoot(host)
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity } } })
  client.setQueryData(['project', 'p'], { id: 'p', name: 'Dự án', members: [], myRole: 'Owner' })
  client.setQueryData(['tasks', 'p', 1, { search: '', label: '' }], { items: [], totalCount: 0, page: 1, pageSize: 20 })
  try {
    await act(async () => root.render(createElement(QueryClientProvider, { client },
      createElement(MemoryRouter, { initialEntries: ['/projects/p'], future: { v7_startTransition: true, v7_relativeSplatPath: true } },
        createElement(Routes, null, createElement(Route, { path: '/projects/:projectId', element: createElement(ProjectBoardPage) }))))))
    expect(host.querySelectorAll('.kanban-column-wrapper')).toHaveLength(3)
    expect(host.querySelector('.kanban-column-wrapper.collapsed')?.textContent).toContain('Done')
    expect(host.textContent).not.toMatch(/In Review|Thêm cột|QA/)
    const expand = host.querySelector<HTMLButtonElement>('button[title="Expand"]')!
    await act(async () => expand.click())
    expect(Array.from(host.querySelectorAll('.column-title-text'), (el) => el.textContent)).toEqual(['To Do', 'In Progress', 'Done'])
    expect(JSON.parse(localStorage.getItem(key)!)).toEqual([])
  } finally {
    act(() => root.unmount())
    localStorage.removeItem(key)
    client.clear()
  }
})
