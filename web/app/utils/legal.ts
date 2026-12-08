export interface LegalSection {
  id: string
  paragraphs: number
  items: number
}

export const privacySections: LegalSection[] = [
  { id: 'summary', paragraphs: 2, items: 0 },
  { id: 'data', paragraphs: 1, items: 8 },
  { id: 'use', paragraphs: 1, items: 0 },
  { id: 'sharing', paragraphs: 1, items: 3 },
  { id: 'retention', paragraphs: 0, items: 4 },
  { id: 'deletion', paragraphs: 2, items: 0 },
  { id: 'rights', paragraphs: 1, items: 0 },
  { id: 'cookies', paragraphs: 1, items: 0 },
  { id: 'children', paragraphs: 1, items: 0 },
  { id: 'changes', paragraphs: 1, items: 0 },
]

export const termsSections: LegalSection[] = [
  { id: 'service', paragraphs: 1, items: 0 },
  { id: 'account', paragraphs: 1, items: 0 },
  { id: 'content', paragraphs: 2, items: 0 },
  { id: 'conduct', paragraphs: 1, items: 4 },
  { id: 'availability', paragraphs: 1, items: 0 },
  { id: 'termination', paragraphs: 1, items: 0 },
  { id: 'liability', paragraphs: 1, items: 0 },
  { id: 'changes', paragraphs: 1, items: 0 },
]

export function legalKeys(kind: 'privacy' | 'terms', sections: LegalSection[]): string[] {
  return sections.flatMap((section) => [
    `legal.${kind}.${section.id}.title`,
    ...Array.from({ length: section.paragraphs }, (_, index) => `legal.${kind}.${section.id}.p${index + 1}`),
    ...Array.from({ length: section.items }, (_, index) => `legal.${kind}.${section.id}.i${index + 1}`),
  ])
}
