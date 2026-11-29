import { describe, expect, it } from 'vitest'
import type { MsQuestion } from '../data/msBuilder'
import { isVisible, scoreDynamic, validateChecklist } from './msDynamic'

const q = (over: Partial<MsQuestion> & { id: string }): MsQuestion => ({
  text: { en: over.id, ar: over.id },
  type: 'yesno',
  weight: 0,
  critical: false,
  required: false,
  ...over,
})
const questions: MsQuestion[] = [
  q({ id: 'greet', type: 'yesno', weight: 40, critical: true }),
  q({
    id: 'how',
    type: 'single',
    weight: 60,
    options: [
      { id: 'warm', label: { en: 'Warm', ar: '' }, score: 100 },
      { id: 'cold', label: { en: 'Cold', ar: '' }, score: 0 },
    ],
  }),
  q({ id: 'why', type: 'text', required: true, showIf: { questionId: 'greet', optionIds: ['no'] } }),
  q({ id: 'proof', type: 'file', showIf: { questionId: 'why', optionIds: ['x'] } }),
]
const c = { name: { en: 'X', ar: '' }, questions }

describe('dynamic checklists', () => {
  it('shows a question only after the answer it depends on', () => {
    expect(isVisible(questions[2], questions, { greet: 'yes' })).toBe(false)
    expect(isVisible(questions[2], questions, { greet: 'no' })).toBe(true)
  })
  it('scores by weight and share, and counts critical failures', () => {
    expect(scoreDynamic(c, { greet: 'yes', how: 'warm' })).toMatchObject({ score: 100, criticalFails: 0 })
    expect(scoreDynamic(c, { greet: 'no', how: 'warm' })).toMatchObject({ score: 60, criticalFails: 1, missing: ['why'] })
  })
  it('rescales over the answered questions', () => {
    expect(scoreDynamic(c, { how: 'cold' }).score).toBe(0)
    expect(scoreDynamic(c, { greet: 'yes' }).score).toBe(100)
  })
  it('validates weights, options and conditions', () => {
    expect(validateChecklist(c)).toEqual([])
    const bad = validateChecklist({
      ...c,
      questions: [{ ...questions[0], weight: 30 }, questions[1], { ...questions[2], showIf: { questionId: 'proof', optionIds: [] } }],
    })
    expect(bad.length).toBe(2)
  })
})
