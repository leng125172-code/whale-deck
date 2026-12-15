import { createApp, h, ref } from '/vue.js'

const form = document.querySelector('form')
const quantity = document.querySelector('#quantity')
const result = ref(null)
const message = ref('')
let serial = 0

function field(label, count, unit) {
  return h('div', [label, h('strong', count + ' ' + unit)])
}
createApp({
  setup: () => () => result.value
    ? [field('需要纸箱', result.value.boxes, '箱'), field('最后一箱', result.value.lastBox, '件')]
    : message.value,
}).mount('#summary')

async function update() {
  const ticket = ++serial
  result.value = null
  message.value = '正在计算…'
  try {
    const response = await fetch('/api/packing?pieces=' + encodeURIComponent(quantity.value))
    if (!response.ok) throw new Error()
    const data = await response.json()
    if (ticket !== serial) return
    document.querySelector('#runtime').textContent = data.runtime
    document.querySelector('#capacity').textContent = '每箱最多装 ' + data.capacity + ' 件。'
    result.value = data
  } catch {
    if (ticket === serial) message.value = '计算失败，请检查数量后重试。'
  }
}
quantity.addEventListener('input', () => {
  serial++
  result.value = null
  message.value = '请重新计算。'
})
form.addEventListener('submit', (event) => {
  event.preventDefault()
  update()
})
update()
