import { expect, type Locator } from '@playwright/test'

export async function checkTextContrast(card: Locator, selectors: string[]) {
  const contrast = await card.evaluate((element, textSelectors) => {
    const context = document.createElement('canvas').getContext('2d')!
    const luminance = () => {
      const linear = Array.from(context.getImageData(0, 0, 1, 1).data.slice(0, 3), (byte) => {
        const channel = byte / 255
        return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4
      })
      return 0.2126 * linear[0]! + 0.7152 * linear[1]! + 0.0722 * linear[2]!
    }
    function paint(color: string) {
      context.fillStyle = color
      context.fillRect(0, 0, 1, 1)
    }
    return textSelectors.map((selector) => {
      const target = element.querySelector(selector)!
      const backgrounds = []
      for (let node: Element | null = target; node; node = node.parentElement) {
        backgrounds.push(getComputedStyle(node).backgroundColor)
        if (node === element) break
      }
      context.clearRect(0, 0, 1, 1)
      backgrounds.reverse().forEach(paint)
      const background = luminance()
      paint(getComputedStyle(target).color)
      const foreground = luminance()
      return (Math.max(background, foreground) + 0.05) / (Math.min(background, foreground) + 0.05)
    })
  }, selectors)
  for (const [index, selector] of selectors.entries()) {
    expect(contrast[index], selector).toBeGreaterThanOrEqual(4.5)
  }
}
