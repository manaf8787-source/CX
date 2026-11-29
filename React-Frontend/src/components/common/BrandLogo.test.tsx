import { describe, expect, it } from 'vitest'
import { render, screen } from '@testing-library/react'
import { BrandLogo } from './BrandLogo'

describe('BrandLogo (the owner\'s CX logo, 19 Nov)', () => {
  // 23 Nov: the owner's new artwork (the X in three strokes, 692 x 348). The SVG files in logo/ are still the earlier artwork (680 x 327),
  // so the drawing is checked here rather than against them.
  it('is the artwork of 23 Nov: the C, the X in three strokes and the point, at 692 x 348', () => {
    const { container } = render(<BrandLogo />)
    const svg = container.querySelector('svg')!
    expect(svg).toHaveAttribute('viewBox', '0 0 692 348')
    expect(svg.querySelectorAll('path')).toHaveLength(5)
    expect(svg.querySelectorAll('g.brand-point-orbit > path')).toHaveLength(1)
  })

  it('takes the text colour for the letters (one logo for both themes) and keeps the orange point', () => {
    const { container } = render(<BrandLogo />)
    const paths = [...container.querySelectorAll('path')]
    for (const letter of paths.slice(0, 4)) expect(letter).toHaveAttribute('fill', 'currentColor')
    expect(paths[4]).toHaveAttribute('fill', 'var(--brand-point)')
  })

  it('animates by default: the point sits in a group that turns round the C; `animated={false}` keeps it still', () => {
    const { container, rerender } = render(<BrandLogo />)
    const svg = container.querySelector('svg')!
    expect(svg).toHaveAttribute('data-animated', 'true')
    expect(svg.querySelector('g.brand-point-orbit > path.brand-point')).toBeInTheDocument()
    rerender(<BrandLogo animated={false} />)
    expect(container.querySelector('svg')).not.toHaveAttribute('data-animated')
  })

  it('is an image named "CX", or hidden when it stands beside the name', () => {
    const { rerender, container } = render(<BrandLogo />)
    expect(screen.getByRole('img', { name: 'CX' })).toBeInTheDocument()
    rerender(<BrandLogo decorative />)
    expect(screen.queryByRole('img')).not.toBeInTheDocument()
    expect(container.querySelector('svg')).toHaveAttribute('aria-hidden', 'true')
  })
})
