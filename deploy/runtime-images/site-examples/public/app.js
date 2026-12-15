const form = document.querySelector('form')
const quantity = document.querySelector('#quantity')
const summary = document.querySelector('#summary')
let serial = 0

function render(data) {
  const parts = [['需要纸箱', data.boxes, '箱'], ['最后一箱', data.lastBox, '件']]
  summary.replaceChildren(...parts.map(([label, count, unit]) => {
    const field = document.createElement('div')
    const number = document.createElement('strong')
    number.textContent = count + ' ' + unit
    field.append(label, number)
    return field
  }))
}

async function update() {
  const ticket = ++serial
  summary.textContent = '正在计算…'
  try {
    const response = await fetch('/api/packing?pieces=' + encodeURIComponent(quantity.value))
    if (!response.ok) throw new Error()
    const result = await response.json()
    if (ticket !== serial) return
    document.querySelector('#runtime').textContent = result.runtime
    document.querySelector('#capacity').textContent = '每箱最多装 ' + result.capacity + ' 件。'
    render(result)
  } catch {
    if (ticket === serial) summary.textContent = '计算失败，请检查数量后重试。'
  }
}
quantity.addEventListener('input', () => {
  serial++
  summary.textContent = '请重新计算。'
})
form.addEventListener('submit', (event) => {
  event.preventDefault()
  update()
})
update()
