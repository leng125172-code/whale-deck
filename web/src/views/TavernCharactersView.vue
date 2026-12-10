<script setup lang="ts">
import { computed, defineAsyncComponent, onBeforeUnmount, ref, watch } from 'vue'
import { ElAvatar, ElInputTag, ElMessageBox, ElSelectV2 } from 'element-plus'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import {
  tavernAvatarLimitMiB,
  tavernCardFileFormat,
  tavernCharacters,
  tavernCreatorNotesLimit,
  tavernLibraryBackupLimit,
} from '@/services/tavernCharacters'
import type {
  TavernBatchTagOperation,
  TavernCardFormat,
  TavernCardImportPreview,
  TavernCardMetadata,
  TavernCharacter,
  TavernCharacterDraft,
  TavernCharacterChatStatistics,
  TavernCharacterFilters,
  TavernCharacterOrganization,
  TavernCharacterPage,
  TavernCharacterReference,
  TavernCharacterSummary,
  TavernCharacterTokenStatistics,
  TavernLibraryLayout,
  TavernLibraryTagStyle,
  TavernTokenizer,
} from '@/services/tavernCharacters'

const TavernSafeMarkdown = defineAsyncComponent(() => import('@/components/TavernSafeMarkdown.vue'))
const TavernPersonaConversion = defineAsyncComponent(
  () => import('@/components/TavernPersonaConversion.vue'),
)
const TavernWorldBookBindings = defineAsyncComponent(
  () => import('@/components/TavernWorldBookBindings.vue'),
)
const TavernEmbeddedWorldBook = defineAsyncComponent(
  () => import('@/components/TavernEmbeddedWorldBook.vue'),
)

const emptyDraft = (): TavernCharacterDraft => ({
  name: '',
  description: '',
  personality: '',
  scenario: '',
  greeting: '',
  alternateGreetings: [],
  exampleDialogue: '',
})
const metadataFields = [
  { key: 'creator', label: '创作者', limit: 512, type: 'text' },
  { key: 'characterVersion', label: '角色卡版本', limit: 128, type: 'text' },
  { key: 'creatorNotes', label: '创作者备注', limit: tavernCreatorNotesLimit, type: 'textarea' },
  { key: 'systemPrompt', label: '角色主提示词覆盖', limit: 16000, type: 'textarea' },
  { key: 'postHistoryInstructions', label: '角色历史后指令覆盖', limit: 16000, type: 'textarea' },
] as const
function editableMetadata(source?: TavernCardMetadata | null) {
  return {
    creator: source?.creator ?? '',
    characterVersion: source?.characterVersion ?? '',
    creatorNotes: source?.creatorNotes ?? '',
    systemPrompt: source?.systemPrompt ?? '',
    postHistoryInstructions: source?.postHistoryInstructions ?? '',
    embeddedTags: [...(source?.embeddedTags ?? [])],
  }
}
const fields = [
  { key: 'description', label: '人物描述', limit: 16000 },
  { key: 'personality', label: '性格摘要', limit: 8000 },
  { key: 'scenario', label: '场景设定', limit: 8000 },
  { key: 'greeting', label: '开场白', limit: 8000 },
  { key: 'exampleDialogue', label: '示例对话', limit: 16000 },
] as const
const librarySortOptions = [
  { value: 'name', label: '名称升序' },
  { value: 'name-descending', label: '名称降序' },
  { value: 'newest', label: '最新创建' },
  { value: 'oldest', label: '最早创建' },
  { value: 'recently-edited', label: '最近编辑' },
  { value: 'favorites', label: '收藏优先' },
  { value: 'most-tokens', label: '卡片 token 最多' },
  { value: 'least-tokens', label: '卡片 token 最少' },
  { value: 'recent-chats', label: '最近聊天' },
  { value: 'most-chats', label: '聊天档案最多' },
  { value: 'least-chats', label: '聊天档案最少' },
] as const
const chatDate = new Intl.DateTimeFormat(undefined, { dateStyle: 'short', timeStyle: 'short' })
const tokenizers = ['cl100k_base', 'o200k_base'] as const
const tagFilterFields = [
  { key: 'includeTags', label: '包含标签' },
  { key: 'excludeTags', label: '排除标签' },
] as const
const batchTagOptions: { value: TavernBatchTagOperation; label: string }[] = [
  { value: 'edit', label: '添加或移除指定标签' },
  { value: 'clear-all', label: '清除全部库标签' },
  { value: 'clear-shared', label: '清除选中角色的共有标签' },
  { value: 'adopt-all', label: '采纳所有内嵌标签' },
  { value: 'adopt-existing', label: '仅采纳角色库已有的内嵌标签' },
]
const maximumBatchRoles = 100
const defaultFilters = (): TavernCharacterFilters => ({
  favoritesOnly: false,
  sort: 'name',
  includeTags: [],
  excludeTags: [],
  tokenizer: 'cl100k_base',
})
const access = ref<'checking' | 'allowed' | 'denied' | 'unavailable'>('checking')
const canTransfer = ref(false)
const cardInput = ref<HTMLInputElement | null>(null)
const reviewImportTags = ref(false)
const pendingImport = ref<{ id: string; preview: TavernCardImportPreview } | null>(null)
const importTags = ref<string[]>([])
const newPreviewTags = computed(
  () =>
    pendingImport.value?.preview.tags.filter(({ exists }) => !exists).map(({ name }) => name) ?? [],
)
const existingPreviewTags = computed(
  () =>
    pendingImport.value?.preview.tags.filter(({ exists }) => exists).map(({ name }) => name) ?? [],
)
const previewTagGroups = computed(() =>
  [
    { label: '角色库已有', tags: existingPreviewTags.value },
    { label: '新标签', tags: newPreviewTags.value },
  ]
    .filter(({ tags }) => tags.length)
    .map(({ label, tags }) => ({
      label,
      options: tags.map((name) => ({ label: name, value: name })),
    })),
)
const avatarInput = ref<HTMLInputElement | null>(null)
const avatarUrl = ref('')
let replaceCard = false
const busy = ref(false)
const error = ref('')
const notice = ref('')
const searchInput = ref('')
const search = ref('')
const filters = ref(defaultFilters())
const appliedFilters = ref(defaultFilters())
const tagOptions = ref<string[]>([])
const tagLoading = ref(false)
let tagRequest = 0
const offset = ref(0)
const page = ref<TavernCharacterPage>({ items: [], nextOffset: null })
const libraryPanel = ref<'batch' | 'tags' | null>(null)
const batchCharacters = ref<TavernCharacterReference[]>([])
const batchIds = computed(() => new Set(batchCharacters.value.map(({ id }) => id)))
const batchFavorite = ref<'keep' | 'add' | 'remove'>('keep')
const batchTagOperation = ref<TavernBatchTagOperation>('edit')
const batchAddTags = ref<string[]>([])
const batchRemoveTags = ref<string[]>([])
const managedTag = ref('')
const tagReplacement = ref('')
const emptyLayout = (): TavernLibraryLayout => ({ version: 0, foldersEnabled: false, tags: [] })
const libraryLayout = ref(emptyLayout())
const layoutFoldersEnabled = ref(false)
const tagBackground = ref('')
const tagTextColor = ref('')
const tagFolder = ref<TavernLibraryTagStyle['folder']>('none')
const tagPosition = ref(1)
const libraryFile = ref<HTMLInputElement | null>(null)
const libraryFolders = computed(() =>
  libraryLayout.value.foldersEnabled
    ? libraryLayout.value.tags.filter(({ folder }) => folder !== 'none')
    : [],
)
const tagStyles = computed(
  () => new Map(libraryLayout.value.tags.map((tag) => [tag.name.toLowerCase(), tag])),
)
const selected = ref<TavernCharacter | null>(null)
const tokenStatistics = ref<TavernCharacterTokenStatistics | null>(null)
const chatStatistics = ref<TavernCharacterChatStatistics | null>(null)
const statisticsTokenizer = ref<TavernTokenizer>('cl100k_base')
const mode = ref<'new' | 'edit' | 'copy' | null>(null)
const draft = ref<TavernCharacterDraft>(emptyDraft())
const cardMetadata = ref(editableMetadata())
const libraryTags = ref<string[]>([])
const showNotesPreview = ref(false)
const pendingId = ref('')
let controller = new AbortController()

function clearSelection() {
  showAvatar()
  selected.value = null
  draft.value = emptyDraft()
  cardMetadata.value = editableMetadata()
  libraryTags.value = []
  showNotesPreview.value = false
  mode.value = null
  pendingId.value = ''
}

watch([() => selected.value?.id, () => selected.value?.version, statisticsTokenizer], () => {
  tokenStatistics.value = null
})
watch(
  () => selected.value?.id,
  () => {
    chatStatistics.value = null
  },
)

function showLibraryPanel(panel: typeof libraryPanel.value) {
  libraryPanel.value = panel
  batchCharacters.value = []
  batchFavorite.value = 'keep'
  batchTagOperation.value = 'edit'
  batchAddTags.value = []
  batchRemoveTags.value = []
  managedTag.value = ''
  tagReplacement.value = ''
  layoutFoldersEnabled.value = libraryLayout.value.foldersEnabled
}

function applyLibraryLayout(layout: TavernLibraryLayout) {
  libraryLayout.value = layout
  layoutFoldersEnabled.value = layout.foldersEnabled
  for (const filter of [filters.value, appliedFilters.value]) {
    if (!libraryFolders.value.some(({ name }) => name === filter.folder)) delete filter.folder
  }
}

watch(managedTag, (name) => {
  const style = tagStyles.value.get(name.toLowerCase())
  tagBackground.value = style?.background ?? ''
  tagTextColor.value = style?.textColor ?? ''
  tagFolder.value = style?.folder ?? 'none'
  tagPosition.value = style
    ? libraryLayout.value.tags.indexOf(style) + 1
    : libraryLayout.value.tags.length + 1
})

async function run(action: (signal: AbortSignal) => Promise<void>, transfer = false) {
  if (busy.value) return
  const signal = controller.signal
  busy.value = true
  error.value = ''
  notice.value = ''
  try {
    await action(signal)
  } catch (reason) {
    if (signal.aborted) return
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
      if (reason.status === 403 && transfer) {
        const resolved = await tavernCharacters.access(signal).catch(() => null)
        if (signal.aborted) return
        if (resolved?.allowed) {
          canTransfer.value = resolved.canTransfer === true
          error.value = '当前账号没有角色卡传输权限。'
          return
        }
      }
      access.value = 'denied'
      canTransfer.value = false
      page.value = { items: [], nextOffset: null }
      tagOptions.value = []
      applyLibraryLayout(emptyLayout())
      showLibraryPanel(null)
      clearSelection()
    } else {
      if (access.value === 'checking') access.value = 'unavailable'
      if (reason instanceof ApiError && reason.problem.code === 'TAVERN_CARD_LINK_NOT_APPROVED') {
        error.value = '请使用受支持的角色页面链接或 HTTPS 卡片直链。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_CHARACTER_TAGS_INVALID'
      ) {
        error.value = '标签最多 64 个，每项不超过 80 个字符，并且不能重复或留空。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_CHARACTER_FILTER_TAGS_CONFLICT'
      ) {
        error.value = '请从包含或排除条件中移除重复的标签。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_CHARACTER_BATCH_TAGS_CONFLICT'
      ) {
        error.value = '同一标签只能在添加或移除中选择一项。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_LIBRARY_LAYOUT_INVALID'
      ) {
        error.value = '检查标签配置。颜色请使用六位十六进制，例如 #3B82F6。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_LIBRARY_LAYOUT_CHANGED'
      ) {
        error.value = '标签布局已变化，请重新读取布局再保存。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_LIBRARY_FOLDER_NOT_FOUND'
      ) {
        error.value = '当前文件夹已变化，请重新读取布局。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_LIBRARY_BACKUP_INVALID'
      ) {
        error.value = '备份文件无效，请选择 WhaleDeck 角色分类备份。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_LIBRARY_BACKUP_LIMIT'
      ) {
        error.value = '角色库备份超过大小上限。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_CARD_PREVIEW_NOT_FOUND'
      ) {
        pendingImport.value = null
        importTags.value = []
        error.value = '角色卡预览已失效，请重新选择文件或链接。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_CARD_PREVIEW_CAPACITY'
      ) {
        error.value = '角色卡预览暂时繁忙，请稍后重试。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_CHARACTER_CARD_METADATA_TOO_LARGE'
      ) {
        error.value = '角色卡资料超过大小限制，请缩短备注或减少内嵌标签。'
      } else if (reason instanceof ApiError && reason.problem.code === 'TAVERN_REGEX_INVALID') {
        error.value = '角色卡中的正则规则字段无效，原卡片和草稿已保留。'
      } else if (reason instanceof ApiError && reason.problem.code === 'TAVERN_REGEX_LIMIT') {
        error.value = '角色卡中的正则规则超过处理上限，原卡片和草稿已保留。'
      } else if (reason instanceof ApiError && reason.problem.code === 'TAVERN_REGEX_BUDGET') {
        error.value = '个人规则存储空间已满，请清理不再使用的规则后重试。'
      } else if (reason instanceof ApiError && reason.problem.code === 'TAVERN_REGEX_BUSY') {
        error.value = '另一个角色卡或规则操作正在进行，请稍后重试。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_CARD_LINK_UNAVAILABLE'
      ) {
        error.value = '暂时无法下载角色卡，请确认原链接仍可访问。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_CARD_LINK_RATE_LIMITED'
      ) {
        error.value = '角色卡来源正在限流，请稍后重试。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_CARD_EXPORT_REQUIRES_CHARX'
      ) {
        error.value = '请下载 CHARX，以保留角色卡中的全部附加文件。'
      } else if (
        reason instanceof ApiError &&
        reason.problem.code === 'TAVERN_CHARACTER_PNG_INVALID'
      ) {
        error.value = 'PNG 或 APNG 图像无效，或其尺寸超过限制。'
      } else {
        error.value =
          reason instanceof ApiError && reason.status === 429
            ? reason.message
            : reason instanceof ApiError && reason.status === 409
              ? '角色版本已变化或编号已登记，请重新读取角色后核对。'
              : '无法完成请求，请稍后重试。'
      }
    }
  } finally {
    if (!signal.aborted) busy.value = false
  }
}

async function readList(
  targetOffset: number,
  query: string,
  signal: AbortSignal,
  filter = appliedFilters.value,
) {
  const value = await tavernCharacters.list(query, targetOffset, filter, signal)
  if (signal.aborted) return
  page.value = value
  offset.value = targetOffset
  search.value = query
  appliedFilters.value = filter
}

function applyFilters() {
  const filter = {
    ...filters.value,
    includeTags: [...filters.value.includeTags],
    excludeTags: [...filters.value.excludeTags],
  }
  return run((signal) => readList(0, searchInput.value.trim(), signal, filter))
}

function resetFilters() {
  searchInput.value = ''
  filters.value = defaultFilters()
  return applyFilters()
}

function openLibraryFolder(folder?: string) {
  filters.value = { ...filters.value, folder }
  return applyFilters()
}

async function searchTags(term: string) {
  const request = ++tagRequest
  const signal = controller.signal
  tagLoading.value = true
  try {
    const tags = await tavernCharacters.tags(term.trim(), signal)
    if (!signal.aborted && request === tagRequest && access.value === 'allowed')
      tagOptions.value = tags
  } catch (reason) {
    if (signal.aborted || request !== tagRequest) return
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
      access.value = 'denied'
      canTransfer.value = false
      page.value = { items: [], nextOffset: null }
      tagOptions.value = []
      applyLibraryLayout(emptyLayout())
      showLibraryPanel(null)
      clearSelection()
    } else error.value = '暂时无法查找角色库标签。'
  } finally {
    if (request === tagRequest) tagLoading.value = false
  }
}

function refreshAccess() {
  return run(async (signal) => {
    access.value = 'checking'
    const result = await tavernCharacters.access(signal)
    if (signal.aborted) return
    if (!result.allowed) {
      access.value = 'denied'
      return
    }
    const layout = await tavernCharacters.layout(signal)
    if (signal.aborted) return
    applyLibraryLayout(layout)
    await readList(0, '', signal)
    if (!signal.aborted) {
      access.value = 'allowed'
      canTransfer.value = result.canTransfer === true
    }
  })
}

watch(
  () => authSession.user.value?.subject,
  (subject) => {
    controller.abort()
    controller = new AbortController()
    busy.value = false
    canTransfer.value = false
    reviewImportTags.value = false
    pendingImport.value = null
    importTags.value = []
    searchInput.value = ''
    filters.value = defaultFilters()
    appliedFilters.value = defaultFilters()
    tagOptions.value = []
    tagLoading.value = false
    tagRequest++
    notice.value = ''
    page.value = { items: [], nextOffset: null }
    applyLibraryLayout(emptyLayout())
    showLibraryPanel(null)
    clearSelection()
    if (subject) void refreshAccess()
    else access.value = 'denied'
  },
  { immediate: true },
)
onBeforeUnmount(() => {
  controller.abort()
  showAvatar()
})

function showAvatar(image?: Blob) {
  if (avatarUrl.value) URL.revokeObjectURL(avatarUrl.value)
  avatarUrl.value = image ? URL.createObjectURL(image) : ''
}

function readAvatar(id: string, signal: AbortSignal) {
  return tavernCharacters.avatar(
    id,
    window.matchMedia('(prefers-reduced-motion: reduce)').matches,
    signal,
  )
}

async function useCharacter(value: TavernCharacter, signal: AbortSignal) {
  showAvatar()
  selected.value = value
  draft.value = { ...value.draft, alternateGreetings: [...value.draft.alternateGreetings] }
  cardMetadata.value = editableMetadata(value.draft.metadata)
  libraryTags.value = [...(value.organization?.tags ?? [])]
  showNotesPreview.value = false
  mode.value = 'edit'
  pendingId.value = ''
  const image = await readAvatar(value.id, signal)
  if (!signal.aborted) showAvatar(image)
}

function receivePersonaConversionError(reason: unknown) {
  return run(() => Promise.reject(reason))
}

function loadCharacter(id: string) {
  return run(async (signal) => {
    const value = await tavernCharacters.get(id, signal)
    if (!signal.aborted) await useCharacter(value, signal)
  })
}

function readTokenStatistics() {
  const id = selected.value?.id
  if (!id || mode.value !== 'edit') return
  return run(async (signal) => {
    const statistics = await tavernCharacters.tokenStatistics(id, statisticsTokenizer.value, signal)
    if (!signal.aborted) tokenStatistics.value = statistics
  })
}

function readChatStatistics() {
  const id = selected.value?.id
  if (!id) return
  return run(async (signal) => {
    const statistics = await tavernCharacters.chatStatistics(id, signal)
    if (!signal.aborted) chatStatistics.value = statistics
  })
}

function uploadAvatar(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file) return
  if (file.size > tavernAvatarLimitMiB * 1024 * 1024) {
    error.value = `角色头像大小须在 ${tavernAvatarLimitMiB} MiB 以内。`
    return
  }
  const type = file.type === 'image/apng' || /\.apng$/i.test(file.name) ? 'image/apng' : 'image/png'
  return changeAvatar(file.slice(0, file.size, type))
}

function changeAvatar(file: Blob | null) {
  const original = selected.value
  if (!original || mode.value !== 'edit') return
  return run(async (signal) => {
    const saved = await tavernCharacters.updateAvatar(original.id, original.version, file, signal)
    if (signal.aborted) return
    selected.value = saved
    const image = file ? await readAvatar(saved.id, signal) : undefined
    if (signal.aborted) return
    showAvatar(image)
    notice.value = file ? '角色头像已保存。' : '角色头像已移除。'
  })
}

function saveOrganization(organization: TavernCharacterOrganization, tagsChanged = false) {
  const original = selected.value
  if (!original || mode.value !== 'edit') return
  return run(async (signal) => {
    const saved = await tavernCharacters.organize(
      original.id,
      original.version,
      organization,
      signal,
    )
    if (signal.aborted) return
    selected.value = saved
    if (tagsChanged) libraryTags.value = [...(saved.organization?.tags ?? [])]
    notice.value = tagsChanged
      ? '角色库标签已保存。'
      : organization.favorite
        ? '角色已收藏。'
        : '已取消收藏。'
    await readList(0, search.value, signal)
  })
}

function reconcileOpenOrganization(summary: TavernCharacterSummary | null | undefined) {
  const open = selected.value
  if (!open || open.id !== summary?.id || !summary.organization) return
  const previous = open.organization?.tags ?? []
  if (
    libraryTags.value.length === previous.length &&
    libraryTags.value.every((tag, index) => tag === previous[index])
  )
    libraryTags.value = [...summary.organization.tags]
  selected.value = { ...open, version: summary.version, organization: summary.organization }
}

function selectBatchPage() {
  const remaining = maximumBatchRoles - batchCharacters.value.length
  batchCharacters.value.push(
    ...page.value.items
      .filter(({ id }) => !batchIds.value.has(id))
      .slice(0, remaining)
      .map(({ id, version }) => ({ id, expectedVersion: version })),
  )
}

function selectBatchCharacter(item: TavernCharacterSummary, chosen: boolean) {
  if (chosen) {
    if (!batchIds.value.has(item.id) && batchCharacters.value.length < maximumBatchRoles)
      batchCharacters.value.push({ id: item.id, expectedVersion: item.version })
  } else {
    batchCharacters.value = batchCharacters.value.filter(({ id }) => id !== item.id)
  }
}

async function saveBatchOrganization() {
  const characters = [...batchCharacters.value]
  const operation = batchTagOperation.value
  const signal = controller.signal
  if (!characters.length || busy.value) return
  const current = selected.value
  const open = characters.find(
    ({ id, expectedVersion }) => id === current?.id && expectedVersion === current.version,
  )
  const favorite = batchFavorite.value === 'keep' ? null : batchFavorite.value === 'add'
  const addTags = operation === 'edit' ? [...batchAddTags.value] : []
  const removeTags = operation === 'edit' ? [...batchRemoveTags.value] : []
  if (operation === 'edit' && favorite === null && !addTags.length && !removeTags.length) return
  if (operation === 'clear-all' || operation === 'clear-shared') {
    const scope = operation === 'clear-all' ? '全部库标签' : '共有的库标签'
    try {
      await ElMessageBox.confirm(
        `清除选中的 ${characters.length} 个角色的${scope}？`,
        '批量清除角色库标签',
        {
          confirmButtonText: '清除标签',
          cancelButtonText: '取消',
          type: 'warning',
        },
      )
    } catch {
      return
    }
    if (signal.aborted) return
  }
  return run(async (requestSignal) => {
    const saved = await tavernCharacters.organizeBatch(
      characters,
      {
        favorite,
        addTags,
        removeTags,
        tagOperation: operation,
      },
      requestSignal,
    )
    if (requestSignal.aborted) return
    reconcileOpenOrganization(saved.find(({ id }) => id === open?.id))
    notice.value = `已处理 ${saved.length} 个角色的分类。`
    showLibraryPanel('batch')
    await readList(0, search.value, requestSignal)
  })
}

async function removeManagedTag() {
  const tag = managedTag.value
  const signal = controller.signal
  if (!tag || busy.value) return
  try {
    await ElMessageBox.confirm(`从所有使用该标签的私有角色中移除「${tag}」？`, '移除角色库标签', {
      type: 'warning',
      confirmButtonText: '移除标签',
      cancelButtonText: '取消',
    })
  } catch {
    return
  }
  if (!signal.aborted && managedTag.value === tag) await changeManagedTag(null)
}

function changeManagedTag(replacement: string | null) {
  const tag = managedTag.value
  if (!tag || replacement === '') return
  const open = selected.value
  return run(async (signal) => {
    const result = await tavernCharacters.changeTag(
      tag,
      replacement,
      open ? { id: open.id, expectedVersion: open.version } : null,
      signal,
    )
    if (signal.aborted) return
    reconcileOpenOrganization(result.updatedCharacter)
    if (result.affected || result.layout.version !== libraryLayout.value.version) {
      for (const filter of [filters.value, appliedFilters.value]) {
        const { includeTags, excludeTags } = filter
        filter.includeTags = relabelFilter(includeTags, excludeTags, tag, replacement)
        filter.excludeTags = relabelFilter(excludeTags, includeTags, tag, replacement)
        if (filter.folder?.toLowerCase() === tag.toLowerCase())
          filter.folder = replacement ?? undefined
      }
    }
    applyLibraryLayout(result.layout)
    notice.value = `已更新 ${result.affected} 个角色的库标签。`
    showLibraryPanel('tags')
    tagRequest++
    tagLoading.value = false
    tagOptions.value = []
    await readList(0, search.value, signal)
  })
}

function saveLibraryLayout() {
  const name = managedTag.value.trim()
  const current = libraryLayout.value
  const tags = current.tags.filter((tag) => !name || tag.name.toLowerCase() !== name.toLowerCase())
  if (name) {
    tags.splice(tagPosition.value - 1, 0, {
      name,
      background: tagBackground.value.trim() || null,
      textColor: tagTextColor.value.trim() || null,
      folder: tagFolder.value,
    })
  }
  return run(async (signal) => {
    const layout = await tavernCharacters.saveLayout(
      {
        version: current.version,
        foldersEnabled: layoutFoldersEnabled.value,
        tags,
      },
      signal,
    )
    if (signal.aborted) return
    applyLibraryLayout(layout)
    notice.value = '角色库布局已保存。'
    await readList(0, search.value, signal)
  })
}

function reloadLibraryLayout() {
  return run(async (signal) => {
    const layout = await tavernCharacters.layout(signal)
    if (signal.aborted) return
    applyLibraryLayout(layout)
    showLibraryPanel('tags')
    await readList(0, search.value, signal)
  })
}

function downloadLibrary() {
  if (!canTransfer.value) return
  return run(async (signal) => {
    const file = await tavernCharacters.backupLibrary(signal)
    if (!signal.aborted) downloadBlob(file, 'whaledeck-character-library.json')
  }, true)
}

async function restoreLibrary(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  const signal = controller.signal
  if (!file || busy.value || !canTransfer.value) return
  const expectedVersion = libraryLayout.value.version
  if (file.size > tavernLibraryBackupLimit) {
    error.value = '角色库备份须在 7 MiB 以内。'
    return
  }
  let backup: unknown
  try {
    backup = JSON.parse(await file.text())
  } catch {
    if (!signal.aborted) error.value = '无法读取这个 JSON 备份。'
    return
  }
  if (signal.aborted) return
  try {
    await ElMessageBox.confirm(
      '将恢复文件中的角色收藏、标签和布局。角色卡正文及头像会保留。',
      '恢复角色库分类',
      {
        confirmButtonText: '恢复分类',
        cancelButtonText: '取消',
        type: 'warning',
      },
    )
  } catch {
    return
  }
  if (signal.aborted || !canTransfer.value) return
  const open = selected.value
  return run(async (requestSignal) => {
    const saved = await tavernCharacters.restoreLibrary(
      expectedVersion,
      backup,
      open ? { id: open.id, expectedVersion: open.version } : null,
      requestSignal,
    )
    if (requestSignal.aborted) return
    reconcileOpenOrganization(saved.updatedCharacter)
    applyLibraryLayout(saved.layout)
    showLibraryPanel('tags')
    notice.value = `已恢复 ${saved.updated} 个角色的分类，跳过 ${saved.skipped} 个不可用角色。`
    await readList(0, search.value, requestSignal)
  }, true)
}

function relabelFilter(tags: string[], opposite: string[], before: string, after: string | null) {
  const equals = (value: string, other: string) => value.toLowerCase() === other.toLowerCase()
  const targetInUse =
    after && [...tags, ...opposite].some((value) => equals(value, after) && !equals(value, before))
  return tags.flatMap((value) =>
    !equals(value, before) ? [value] : after && !targetInUse ? [after] : [],
  )
}

function toggleFavorite() {
  const current = selected.value?.organization
  return saveOrganization({ favorite: !current?.favorite, tags: current?.tags ?? [] })
}

function mergeEmbeddedTags() {
  const tags = [...libraryTags.value]
  const used = new Set(tags.map((tag) => tag.toLowerCase()))
  for (const value of selected.value?.draft.metadata?.embeddedTags ?? []) {
    const tag = value.trim()
    const key = tag.toLowerCase()
    if (used.has(key)) continue
    tags.push(tag)
    used.add(key)
  }
  if (tags.length > 64 || tags.some((tag) => !tag.length || tag.length > 80)) {
    error.value = '合并后的标签超出角色库限制，请先调整内嵌标签。'
    return
  }
  libraryTags.value = tags
}

function startNew() {
  clearSelection()
  error.value = ''
  notice.value = ''
  pendingId.value = createIdempotencyKey()
  mode.value = 'new'
}

function startCopy() {
  if (!selected.value) return
  draft.value = emptyDraft()
  error.value = ''
  notice.value = ''
  pendingId.value = createIdempotencyKey()
  mode.value = 'copy'
}

function save() {
  return run(async (signal) => {
    const original = selected.value
    const id = pendingId.value
    const name = draft.value.name.trim()
    if (!name || !mode.value) return
    const previousMetadata = editableMetadata(original?.draft.metadata)
    const nextMetadata: TavernCardMetadata = {}
    for (const { key } of metadataFields) {
      if (cardMetadata.value[key] !== previousMetadata[key])
        nextMetadata[key] = cardMetadata.value[key]
    }
    const tags = cardMetadata.value.embeddedTags
    if (
      tags.length !== previousMetadata.embeddedTags.length ||
      tags.some((tag, index) => tag !== previousMetadata.embeddedTags[index])
    )
      nextMetadata.embeddedTags = tags
    const value =
      mode.value === 'copy' && original
        ? await tavernCharacters.copy(original.id, id, original.version, name, signal)
        : await tavernCharacters.save(
            original?.id ?? id,
            original?.version ?? 0,
            { ...draft.value, metadata: nextMetadata },
            signal,
          )
    if (signal.aborted) return
    await useCharacter(value, signal)
    if (signal.aborted) return
    notice.value = '角色已保存。'
    await readList(0, search.value, signal)
  })
}

function remove() {
  return run(async (signal) => {
    const original = selected.value
    if (!original) return
    try {
      await ElMessageBox.confirm('删除后，角色内容将被清除。', '删除角色', {
        confirmButtonText: '删除',
        cancelButtonText: '取消',
        type: 'warning',
      })
    } catch {
      return
    }
    if (signal.aborted) return
    await tavernCharacters.remove(original.id, original.version, signal)
    if (signal.aborted) return
    clearSelection()
    notice.value = '角色已删除。'
    await readList(0, search.value, signal)
  })
}

function chooseCard(replace: boolean) {
  replaceCard = replace
  cardInput.value?.click()
}

function uploadCard(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file || !canTransfer.value) return
  const format = tavernCardFileFormat(file)
  const original = replaceCard ? selected.value : null
  const preview = reviewImportTags.value
  if (replaceCard && !original) return
  return run(async (signal) => {
    const maximumMiB = tavernCharacters.limitMiB(format)
    if (file.size > maximumMiB * 1024 * 1024) {
      error.value = `角色卡大小须在 ${maximumMiB} MiB 以内。`
      return
    }
    if (original && !preview) {
      try {
        await ElMessageBox.confirm('导入后将以角色卡内容替换已保存角色。', '替换角色卡', {
          confirmButtonText: '确认替换',
          cancelButtonText: '取消',
          type: 'warning',
        })
      } catch {
        return
      }
    } else if (!original && !preview) {
      startNew()
    }
    if (signal.aborted) return
    const id = original?.id ?? (preview ? createIdempotencyKey() : pendingId.value)
    const result = await tavernCharacters.import(
      id,
      original?.version ?? 0,
      file,
      format,
      preview,
      signal,
    )
    await receiveImport(id, result, signal)
  }, true)
}

function downloadCard(format: TavernCardFormat) {
  if (!canTransfer.value || !selected.value) return
  const { id, version } = selected.value
  return run(async (signal) => {
    const file = await tavernCharacters.export(id, format, signal, version)
    if (signal.aborted) return
    downloadBlob(file, `tavern-character-${id}.${format}`)
  }, true)
}

function downloadBlob(file: Blob, name: string) {
  const url = URL.createObjectURL(file)
  const link = document.createElement('a')
  link.href = url
  link.download = name
  link.click()
  window.setTimeout(() => URL.revokeObjectURL(url), 500)
}

function importFromLink(replace: boolean) {
  if (!canTransfer.value) return
  const original = replace ? selected.value : null
  const preview = reviewImportTags.value
  if (replace && !original) return
  return run(async (signal) => {
    const sources =
      '支持 Chub、RisuRealm、Pygmalion、AI Character Cards 和 Perchance 的角色链接，以及 GitHub Raw、Catbox、Discord CDN 的卡片直链。'
    const result = await ElMessageBox.prompt(
      original && !preview ? `链接里的卡片将替换当前角色。${sources}` : sources,
      original ? '用链接替换角色卡' : '从链接导入角色卡',
      {
        confirmButtonText: preview ? '预览标签' : original ? '确认替换' : '导入',
        cancelButtonText: '取消',
        inputPattern: /^https:\/\/[^\s]{1,2039}$/i,
        inputErrorMessage: '请输入完整的 HTTPS 角色页面或卡片链接。',
        inputPlaceholder: 'https://',
      },
    ).catch(() => null)
    if (!result || signal.aborted) return
    if (!original && !preview) startNew()
    const id = original?.id ?? (preview ? createIdempotencyKey() : pendingId.value)
    notice.value = '正在下载角色卡…'
    const received = await tavernCharacters
      .importLink(id, original?.version ?? 0, result.value.trim(), preview, signal)
      .finally(() => {
        if (!signal.aborted) notice.value = ''
      })
    await receiveImport(id, received, signal)
  }, true)
}

async function receiveImport(
  id: string,
  result: TavernCharacter | TavernCardImportPreview,
  signal: AbortSignal,
) {
  if (signal.aborted) return
  if ('previewId' in result) {
    pendingImport.value = { id, preview: result }
    importTags.value = []
    return
  }
  pendingImport.value = null
  importTags.value = []
  await useCharacter(result, signal)
  if (signal.aborted) return
  notice.value = '角色卡已导入。'
  await readList(0, search.value, signal)
}

function confirmImportPreview() {
  const pending = pendingImport.value
  if (!pending || !canTransfer.value) return
  return run(async (signal) => {
    const result = await tavernCharacters.confirmImport(
      pending.id,
      pending.preview.previewId,
      importTags.value,
      signal,
    )
    await receiveImport(pending.id, result, signal)
  }, true)
}

function cancelImportPreview() {
  const pending = pendingImport.value
  if (!pending || busy.value) return
  pendingImport.value = null
  importTags.value = []
  error.value = ''
  void tavernCharacters
    .discardImport(pending.id, pending.preview.previewId, controller.signal)
    .catch(() => {})
}
</script>

<template>
  <div class="tavern-characters">
    <header class="page-heading">
      <h1>酒馆角色</h1>
      <div v-if="access === 'allowed'" class="tavern-characters__actions">
        <el-checkbox v-if="canTransfer" v-model="reviewImportTags" :disabled="busy">
          导入前选择内嵌标签
        </el-checkbox>
        <el-button v-if="canTransfer" :disabled="busy" @click="chooseCard(false)"
          >导入角色卡</el-button
        >
        <el-button v-if="canTransfer" :disabled="busy" @click="importFromLink(false)"
          >从链接导入</el-button
        >
        <el-button type="primary" :disabled="busy" @click="startNew">新建角色</el-button>
      </div>
    </header>
    <input
      v-if="canTransfer"
      ref="cardInput"
      aria-label="选择角色卡文件"
      type="file"
      accept=".json,.png,.apng,.charx,application/json,image/png,image/apng"
      hidden
      @change="uploadCard"
    />
    <el-dialog
      :model-value="pendingImport !== null"
      title="选择角色卡标签"
      width="min(480px, calc(100vw - 24px))"
      :show-close="!busy"
      :close-on-press-escape="!busy"
      :close-on-click-modal="false"
      @close="cancelImportPreview"
    >
      <template v-if="pendingImport">
        <el-alert v-if="error" :title="error" type="error" :closable="false" />
        <p>{{ pendingImport.preview.name }}</p>
        <p v-if="pendingImport.preview.replacesExisting">
          确认后会用这张角色卡替换已保存的角色内容。
        </p>
        <template v-if="previewTagGroups.length">
          <ElSelectV2
            v-model="importTags"
            :options="previewTagGroups"
            aria-label="导入到角色库的标签"
            placeholder="搜索并选择标签"
            multiple
            filterable
            collapse-tags
            :multiple-limit="64"
            :disabled="busy"
          />
          <div class="tavern-characters__import-tag-actions tavern-characters__actions">
            <el-button
              :disabled="busy || !existingPreviewTags.length || existingPreviewTags.length > 64"
              @click="importTags = [...existingPreviewTags]"
              >选择已有标签</el-button
            >
            <el-button
              :disabled="busy || pendingImport.preview.tags.length > 64"
              @click="importTags = pendingImport.preview.tags.map(({ name }) => name)"
              >选择全部标签</el-button
            >
            <el-button :disabled="busy || !importTags.length" @click="importTags = []"
              >清空标签选择</el-button
            >
          </div>
        </template>
        <p v-else>这张角色卡没有可采纳的内嵌标签。</p>
      </template>
      <template #footer>
        <el-button :disabled="busy" @click="cancelImportPreview">取消导入</el-button>
        <el-button
          type="primary"
          :loading="busy"
          :disabled="!canTransfer"
          @click="confirmImportPreview"
        >
          {{ pendingImport?.preview.replacesExisting ? '确认替换角色卡' : '确认导入角色卡' }}
        </el-button>
      </template>
    </el-dialog>
    <el-alert v-if="error && !pendingImport" :title="error" type="error" :closable="false" />
    <p v-if="notice" class="tavern-characters__notice" role="status">{{ notice }}</p>
    <p v-if="access === 'checking'" role="status">正在核验酒馆权限</p>
    <el-empty v-else-if="access === 'denied'" description="当前账号没有酒馆使用权限" />
    <el-button v-else-if="access === 'unavailable'" @click="refreshAccess">重新检查</el-button>
    <div v-else class="tavern-characters__layout">
      <section class="panel tavern-characters__list" aria-label="角色列表">
        <el-form class="tavern-characters__search" :disabled="busy" @submit.prevent="applyFilters">
          <el-input
            v-model="searchInput"
            aria-label="角色名称"
            maxlength="120"
            placeholder="搜索名称或角色库标签"
          />
          <el-button native-type="submit" :disabled="busy">搜索</el-button>
          <div class="tavern-characters__filters">
            <el-select v-model="filters.sort" aria-label="角色排序">
              <el-option v-for="option in librarySortOptions" :key="option.value" v-bind="option" />
            </el-select>
            <el-select
              v-if="filters.sort === 'most-tokens' || filters.sort === 'least-tokens'"
              v-model="filters.tokenizer"
              aria-label="角色列表分词方式"
            >
              <el-option
                v-for="encoding in tokenizers"
                :key="encoding"
                :label="encoding"
                :value="encoding"
              />
            </el-select>
            <el-select
              v-for="field in tagFilterFields"
              :key="field.key"
              v-model="filters[field.key]"
              :aria-label="field.label"
              :placeholder="field.label"
              multiple
              :multiple-limit="64"
              filterable
              remote
              :loading="tagLoading"
              :remote-method="searchTags"
              @visible-change="(open: boolean) => open && searchTags('')"
            >
              <el-option v-for="tag in tagOptions" :key="tag" :label="tag" :value="tag" />
            </el-select>
            <div class="tavern-characters__actions">
              <el-checkbox v-model="filters.favoritesOnly">仅收藏</el-checkbox>
              <el-button @click="resetFilters">清除筛选</el-button>
            </div>
          </div>
        </el-form>
        <div class="tavern-characters__actions">
          <el-button
            :disabled="busy || (!page.items.length && libraryPanel !== 'batch')"
            :aria-expanded="libraryPanel === 'batch'"
            @click="showLibraryPanel(libraryPanel === 'batch' ? null : 'batch')"
          >
            批量分类
          </el-button>
          <el-button
            :disabled="busy"
            :aria-expanded="libraryPanel === 'tags'"
            @click="showLibraryPanel(libraryPanel === 'tags' ? null : 'tags')"
          >
            管理标签
          </el-button>
        </div>
        <nav
          v-if="libraryFolders.length"
          class="tavern-characters__actions"
          aria-label="角色文件夹"
        >
          <el-button
            :aria-pressed="!appliedFilters.folder"
            :disabled="busy"
            @click="openLibraryFolder()"
          >
            角色库首页
          </el-button>
          <el-button
            v-for="folder in libraryFolders"
            :key="folder.name"
            :aria-pressed="appliedFilters.folder === folder.name"
            :disabled="busy"
            @click="openLibraryFolder(folder.name)"
          >
            {{ folder.name }}
          </el-button>
        </nav>
        <el-form
          v-if="libraryPanel === 'batch'"
          aria-label="批量分类设置"
          class="tavern-characters__library-panel"
          label-position="top"
          :disabled="busy"
          @submit.prevent="saveBatchOrganization"
        >
          <div class="tavern-characters__actions">
            <el-button
              :disabled="!page.items.length || batchCharacters.length >= maximumBatchRoles"
              @click="selectBatchPage"
            >
              选中本页
            </el-button>
            <el-button :disabled="!batchCharacters.length" @click="batchCharacters = []"
              >清空选择</el-button
            >
            <span>已选 {{ batchCharacters.length }} 个角色</span>
          </div>
          <el-form-item label="批量收藏">
            <el-select v-model="batchFavorite" aria-label="批量收藏">
              <el-option label="保留收藏状态" value="keep" />
              <el-option label="收藏选中角色" value="add" />
              <el-option label="取消选中角色收藏" value="remove" />
            </el-select>
          </el-form-item>
          <el-form-item label="批量标签操作">
            <el-select v-model="batchTagOperation" aria-label="批量标签操作">
              <el-option v-for="option in batchTagOptions" :key="option.value" v-bind="option" />
            </el-select>
          </el-form-item>
          <el-form-item v-if="batchTagOperation === 'edit'" label="批量添加标签">
            <ElInputTag v-model="batchAddTags" aria-label="批量添加标签" :max="64" maxlength="80" />
          </el-form-item>
          <el-form-item v-if="batchTagOperation === 'edit'" label="批量移除标签">
            <ElInputTag
              v-model="batchRemoveTags"
              aria-label="批量移除标签"
              :max="64"
              maxlength="80"
            />
          </el-form-item>
          <el-button
            native-type="submit"
            :disabled="
              !batchCharacters.length ||
              (batchTagOperation === 'edit' &&
                batchFavorite === 'keep' &&
                !batchAddTags.length &&
                !batchRemoveTags.length)
            "
          >
            应用批量分类
          </el-button>
        </el-form>
        <el-form
          v-else-if="libraryPanel === 'tags'"
          aria-label="角色库标签管理"
          class="tavern-characters__library-panel"
          label-position="top"
          :disabled="busy"
          @submit.prevent="changeManagedTag(tagReplacement.trim())"
        >
          <el-form-item label="当前标签">
            <el-select
              v-model="managedTag"
              aria-label="当前标签"
              placeholder="查找当前标签"
              filterable
              remote
              allow-create
              default-first-option
              :loading="tagLoading"
              :remote-method="searchTags"
              @visible-change="(open: boolean) => open && searchTags('')"
            >
              <el-option v-for="tag in tagOptions" :key="tag" :label="tag" :value="tag" />
            </el-select>
          </el-form-item>
          <el-form-item label="新标签名称">
            <el-input v-model="tagReplacement" aria-label="新标签名称" maxlength="80" />
          </el-form-item>
          <div class="tavern-characters__actions">
            <el-button native-type="submit" :disabled="!managedTag || !tagReplacement.trim()"
              >重命名标签</el-button
            >
            <el-button type="danger" text :disabled="!managedTag" @click="removeManagedTag"
              >从角色库移除</el-button
            >
          </div>
          <el-form-item label="标签文件夹">
            <el-checkbox v-model="layoutFoldersEnabled">显示标签文件夹</el-checkbox>
          </el-form-item>
          <template v-if="managedTag">
            <el-form-item label="标签背景色">
              <el-input
                v-model="tagBackground"
                aria-label="标签背景色"
                maxlength="7"
                placeholder="#2563EB"
              />
            </el-form-item>
            <el-form-item label="标签文字色">
              <el-input
                v-model="tagTextColor"
                aria-label="标签文字色"
                maxlength="7"
                placeholder="#FFFFFF"
              />
            </el-form-item>
            <el-form-item label="文件夹类型">
              <el-select v-model="tagFolder" aria-label="文件夹类型">
                <el-option label="普通标签" value="none" />
                <el-option label="开放文件夹" value="open" />
                <el-option label="封闭文件夹" value="closed" />
              </el-select>
            </el-form-item>
            <el-form-item label="标签顺序">
              <el-input-number
                v-model="tagPosition"
                aria-label="标签顺序"
                :min="1"
                :max="Math.min(libraryLayout.tags.length + 1, 512)"
                :step-strictly="true"
              />
            </el-form-item>
          </template>
          <div class="tavern-characters__actions">
            <el-button @click="saveLibraryLayout">保存布局</el-button>
            <el-button @click="reloadLibraryLayout">重新读取布局</el-button>
          </div>
          <div v-if="canTransfer" class="tavern-characters__actions">
            <el-button @click="downloadLibrary">下载分类备份</el-button>
            <el-button @click="libraryFile?.click()">从备份恢复</el-button>
            <input
              ref="libraryFile"
              type="file"
              accept=".json,application/json"
              aria-label="选择角色库备份"
              hidden
              @change="restoreLibrary"
            />
          </div>
        </el-form>
        <p v-if="!page.items.length">暂无匹配角色</p>
        <ul v-else class="tavern-characters__items">
          <li v-for="item in page.items" :key="item.id">
            <el-checkbox
              v-if="libraryPanel === 'batch'"
              :model-value="batchIds.has(item.id)"
              :aria-label="`选择 ${item.name}`"
              :disabled="
                busy || (!batchIds.has(item.id) && batchCharacters.length >= maximumBatchRoles)
              "
              @change="(checked: unknown) => selectBatchCharacter(item, checked === true)"
            />
            <el-button
              link
              :disabled="busy"
              :aria-current="selected?.id === item.id ? 'true' : undefined"
              @click="loadCharacter(item.id)"
            >
              {{ item.name }}
            </el-button>
            <el-tag v-if="typeof item.tokenCount === 'number'" size="small" type="info"
              >{{ item.tokenCount }} token</el-tag
            >
            <el-tag v-if="item.chatStatistics" size="small" type="info"
              >{{ item.chatStatistics.conversations }} 份聊天</el-tag
            >
            <div
              v-if="item.organization?.favorite || item.organization?.tags.length"
              class="tavern-characters__card-tags"
            >
              <el-tag v-if="item.organization?.favorite" size="small" type="warning">收藏</el-tag>
              <el-tag
                v-for="tag in item.organization?.tags"
                :key="tag"
                size="small"
                type="info"
                :color="tagStyles.get(tag.toLowerCase())?.background ?? undefined"
                :style="{ color: tagStyles.get(tag.toLowerCase())?.textColor ?? undefined }"
                >{{ tag }}</el-tag
              >
            </div>
          </li>
        </ul>
        <div v-if="offset || page.nextOffset !== null" class="tavern-characters__actions">
          <el-button
            :disabled="busy || offset === 0"
            @click="run((signal) => readList(Math.max(0, offset - 30), search, signal))"
          >
            上一页
          </el-button>
          <el-button
            :disabled="busy || page.nextOffset === null"
            @click="run((signal) => readList(page.nextOffset ?? offset, search, signal))"
          >
            下一页
          </el-button>
        </div>
      </section>
      <section v-if="mode" class="panel tavern-characters__editor" aria-label="角色编辑">
        <h2>{{ mode === 'new' ? '新建角色' : mode === 'copy' ? '复制角色' : '编辑角色' }}</h2>
        <el-form label-position="top" :disabled="busy" @submit.prevent="save">
          <el-form-item label="名称" required>
            <el-input v-model="draft.name" aria-label="名称" maxlength="120" />
          </el-form-item>
          <el-form-item v-if="mode === 'edit'" label="角色头像">
            <div class="tavern-characters__avatar">
              <ElAvatar :size="64" :src="avatarUrl" alt="角色头像">
                {{ selected?.draft.name.slice(0, 1) }}
              </ElAvatar>
              <input
                ref="avatarInput"
                aria-label="选择角色头像"
                type="file"
                accept=".png,.apng,image/png,image/apng"
                hidden
                @change="uploadAvatar"
              />
              <div class="tavern-characters__actions">
                <el-button @click="avatarInput?.click()">上传头像</el-button>
                <el-button v-if="avatarUrl" @click="changeAvatar(null)">移除头像</el-button>
              </div>
            </div>
          </el-form-item>
          <fieldset v-if="mode === 'edit'" class="tavern-characters__metadata">
            <legend>卡片文本 token</legend>
            <el-form-item label="分词方式">
              <el-select v-model="statisticsTokenizer" aria-label="文本统计分词方式">
                <el-option
                  v-for="encoding in tokenizers"
                  :key="encoding"
                  :label="encoding"
                  :value="encoding"
                />
              </el-select>
            </el-form-item>
            <el-button @click="readTokenStatistics">统计已保存文本</el-button>
            <el-descriptions
              v-if="tokenStatistics"
              :column="1"
              class="tavern-characters__token-statistics"
            >
              <el-descriptions-item label="姓名、描述、性格、场景">{{
                tokenStatistics.permanent
              }}</el-descriptions-item>
              <el-descriptions-item label="首条开场白">{{
                tokenStatistics.opening
              }}</el-descriptions-item>
              <el-descriptions-item label="备选开场白合计">{{
                tokenStatistics.alternateGreetings
              }}</el-descriptions-item>
              <el-descriptions-item label="示例对话">{{
                tokenStatistics.exampleDialogue
              }}</el-descriptions-item>
              <el-descriptions-item label="卡片文本合计">{{
                tokenStatistics.total
              }}</el-descriptions-item>
            </el-descriptions>
          </fieldset>
          <fieldset v-if="mode === 'edit'" class="tavern-characters__metadata">
            <legend>聊天统计</legend>
            <el-button @click="readChatStatistics">查看聊天统计</el-button>
            <el-descriptions
              v-if="chatStatistics"
              :column="1"
              class="tavern-characters__token-statistics"
            >
              <el-descriptions-item label="保存的聊天档案">{{
                chatStatistics.conversations
              }}</el-descriptions-item>
              <el-descriptions-item label="最近聊天">{{
                chatStatistics.lastActivityAtUtc
                  ? chatDate.format(new Date(chatStatistics.lastActivityAtUtc))
                  : '暂无'
              }}</el-descriptions-item>
            </el-descriptions>
          </fieldset>
          <fieldset v-if="mode === 'edit'" class="tavern-characters__metadata">
            <legend>角色库分类</legend>
            <el-form-item label="角色库标签">
              <ElInputTag
                v-model="libraryTags"
                aria-label="角色库标签"
                placeholder="输入标签后按回车"
                :max="64"
                :maxlength="80"
              />
            </el-form-item>
            <div class="tavern-characters__actions">
              <el-button
                :aria-pressed="selected?.organization?.favorite ?? false"
                @click="toggleFavorite"
              >
                {{ selected?.organization?.favorite ? '取消收藏' : '收藏角色' }}
              </el-button>
              <el-button
                v-if="selected?.draft.metadata?.embeddedTags?.length"
                @click="mergeEmbeddedTags"
              >
                合并角色卡内嵌标签
              </el-button>
              <el-button
                @click="
                  saveOrganization(
                    { favorite: selected?.organization?.favorite ?? false, tags: libraryTags },
                    true,
                  )
                "
                >保存标签</el-button
              >
            </div>
          </fieldset>
          <template v-if="mode !== 'copy'">
            <fieldset class="tavern-characters__metadata">
              <legend>角色卡资料</legend>
              <el-form-item v-for="field in metadataFields" :key="field.key" :label="field.label">
                <el-input
                  v-model="cardMetadata[field.key]"
                  :aria-label="field.label"
                  :maxlength="field.limit"
                  :type="field.type"
                />
                <template v-if="field.key === 'creatorNotes' && cardMetadata.creatorNotes">
                  <el-button
                    link
                    :aria-expanded="showNotesPreview"
                    @click="showNotesPreview = !showNotesPreview"
                  >
                    {{ showNotesPreview ? '收起备注预览' : '预览创作者备注' }}
                  </el-button>
                  <TavernSafeMarkdown
                    v-if="showNotesPreview"
                    label="创作者备注预览"
                    :source="cardMetadata.creatorNotes"
                  />
                </template>
              </el-form-item>
              <p>
                角色提示词覆盖需在聊天的“提示词设置”中启用。覆盖中可用
                <code v-pre>{{ original }}</code> 嵌入对应默认提示词。
              </p>
              <el-form-item label="角色卡内嵌标签">
                <ElInputTag
                  v-model="cardMetadata.embeddedTags"
                  aria-label="角色卡内嵌标签"
                  placeholder="输入标签后按回车"
                  :max="64"
                  :maxlength="80"
                />
              </el-form-item>
            </fieldset>
            <el-form-item v-for="field in fields" :key="field.key" :label="field.label">
              <el-input
                v-model="draft[field.key]"
                :aria-label="field.label"
                type="textarea"
                :maxlength="field.limit"
              />
            </el-form-item>
            <fieldset class="tavern-characters__greetings">
              <legend>备选开场白</legend>
              <div
                v-for="(_, index) in draft.alternateGreetings"
                :key="index"
                class="tavern-characters__alternate"
              >
                <el-input
                  v-model="draft.alternateGreetings[index]"
                  :aria-label="'备选开场白 ' + (index + 1)"
                  type="textarea"
                  maxlength="8000"
                />
                <el-button
                  :aria-label="'移除备选开场白 ' + (index + 1)"
                  @click="draft.alternateGreetings.splice(index, 1)"
                  >移除</el-button
                >
              </div>
              <el-button
                :disabled="draft.alternateGreetings.length >= 16"
                @click="draft.alternateGreetings.push('')"
                >添加备选开场白</el-button
              >
            </fieldset>
          </template>
          <div class="tavern-characters__actions">
            <el-button type="primary" native-type="submit" :disabled="!draft.name.trim()"
              >保存角色</el-button
            >
            <el-button v-if="mode === 'edit'" @click="startCopy">复制角色</el-button>
            <TavernPersonaConversion
              v-if="mode === 'edit' && selected"
              :key="selected.id + ':' + selected.version"
              :character-id="selected.id"
              :disabled="busy"
              @error="receivePersonaConversionError"
            />
            <TavernWorldBookBindings
              v-if="mode === 'edit' && selected"
              :key="selected.id"
              scope="character"
              :target-id="selected.id"
              :disabled="busy"
              @error="receivePersonaConversionError"
            />
            <TavernEmbeddedWorldBook
              v-if="mode === 'edit' && selected"
              :key="selected.id + ':' + selected.version"
              :character-id="selected.id"
              :disabled="busy"
              @error="receivePersonaConversionError"
            />
            <el-button
              v-if="mode === 'edit' && selected"
              tag="router-link"
              :to="{ name: 'tavern-chat', query: { characterId: selected.id } }"
            >
              聊天档案
            </el-button>
            <el-button v-if="mode === 'edit' && canTransfer" @click="chooseCard(true)"
              >替换角色卡</el-button
            >
            <el-button v-if="mode === 'edit' && canTransfer" @click="importFromLink(true)"
              >用链接替换</el-button
            >
            <el-button v-if="mode === 'edit' && canTransfer" @click="downloadCard('json')"
              >下载 JSON</el-button
            >
            <el-button v-if="mode === 'edit' && canTransfer" @click="downloadCard('png')"
              >下载 PNG</el-button
            >
            <el-button v-if="mode === 'edit' && canTransfer" @click="downloadCard('charx')"
              >下载 CHARX</el-button
            >
            <el-button v-if="mode === 'edit'" type="danger" plain @click="remove"
              >删除角色</el-button
            >
            <el-button
              v-if="error && (pendingId || selected)"
              @click="loadCharacter(pendingId || selected?.id || '')"
            >
              重新读取角色
            </el-button>
            <el-button @click="clearSelection">关闭编辑</el-button>
          </div>
        </el-form>
      </section>
    </div>
  </div>
</template>

<style scoped>
.tavern-characters {
  display: grid;
  gap: 16px;
}
.tavern-characters__notice {
  margin: 0;
  color: var(--el-text-color-regular);
}
.tavern-characters__layout {
  display: grid;
  align-items: start;
  grid-template-columns: minmax(0, 1fr) minmax(0, 2fr);
  gap: 16px;
}
.tavern-characters__list,
.tavern-characters__editor {
  min-width: 0;
  padding: 16px;
}
.tavern-characters__search {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto;
  gap: 8px;
}
.tavern-characters__editor h2 {
  margin-top: 0;
}
.tavern-characters__items {
  display: grid;
  gap: 8px;
  padding: 0;
  list-style: none;
}
.tavern-characters__library-panel {
  margin-block: 12px;
}
.tavern-characters__token-statistics {
  margin-top: 8px;
}
.tavern-characters__import-tag-actions {
  margin-top: 12px;
}
.tavern-characters__items .el-button {
  max-width: 100%;
  height: auto;
  text-align: start;
  white-space: normal;
  overflow-wrap: anywhere;
}
.tavern-characters__items .el-button[aria-current] {
  font-weight: 700;
}
.tavern-characters__actions,
.tavern-characters__alternate,
.tavern-characters__card-tags {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}
.tavern-characters__filters {
  grid-column: 1 / -1;
  display: grid;
  gap: 8px;
  min-width: 0;
}
.tavern-characters__actions .el-button + .el-button {
  margin-left: 0;
}
.tavern-characters__avatar {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 12px;
}
.tavern-characters__greetings,
.tavern-characters__metadata {
  min-width: 0;
  margin: 0 0 16px;
  border: 1px solid var(--el-border-color);
  border-radius: var(--el-border-radius-base);
}
.tavern-characters__alternate {
  margin-bottom: 8px;
}
@media (max-width: 760px) {
  .tavern-characters__layout {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
