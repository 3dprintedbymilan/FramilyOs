import type { ExpenseAuthor } from '~/utils/expenses'

export function useExpenseText() {
  const { t } = useI18n()
  const locale = useDateLocale()
  const { user } = useAuth()
  const meId = computed(() => user.value?.id ?? null)

  const isMe = (author: Pick<ExpenseAuthor, 'userId'>) => authorSameAs(author, meId.value)
  const name = (author: ExpenseAuthor) => (author.userId && author.displayName ? author.displayName : t('expenses.formerMember'))
  const who = (author: ExpenseAuthor) => (isMe(author) ? t('expenses.you') : name(author))
  const money = (minor: number, currency: string) => formatMoney(minor, currency, locale.value)
  const day = (date: string) => dayLabel(date, locale.value)

  return { t, locale, meId, isMe, name, who, money, day }
}
