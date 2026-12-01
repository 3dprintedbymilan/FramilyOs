import type { ExpenseAuthor } from '~/utils/expenses'

export function useAuthorText() {
  const { t } = useI18n()
  const locale = useDateLocale()
  const { user } = useAuth()
  const meId = computed(() => user.value?.id ?? null)

  const isMe = (author: Pick<ExpenseAuthor, 'userId'>) => !!meId.value && author.userId === meId.value
  const name = (author: ExpenseAuthor) => (author.userId && author.displayName ? author.displayName : t('people.formerMember'))
  const who = (author: ExpenseAuthor) => (isMe(author) ? t('people.you') : name(author))
  const me = computed<ExpenseAuthor>(() => ({
    userId: user.value?.id ?? null,
    displayName: user.value?.displayName ?? '',
    hasAvatar: false,
    isFormerMember: false,
  }))

  return { t, locale, meId, isMe, name, who, me }
}
