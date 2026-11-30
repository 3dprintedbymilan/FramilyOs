export interface NavItem {
  key: string
  path: string
  icon: string
}

export const navItems: readonly NavItem[] = [
  { key: 'home', path: '/', icon: 'M3 11l9-8 9 8M5 10v10h5v-6h4v6h5V10' },
  { key: 'spaces', path: '/spaces', icon: 'M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z' },
  { key: 'feed', path: '/feed', icon: 'M4 5h16M4 12h16M4 19h10' },
  { key: 'events', path: '/events', icon: 'M5 5h14v15H5zM5 9h14M9 3v4M15 3v4' },
  { key: 'memories', path: '/memories', icon: 'M4 5h16v14H4zM4 15l5-5 4 4 3-3 4 4M9 9h.01' },
  { key: 'calendar', path: '/calendar', icon: 'M4 6h16v14H4zM4 10h16M8 14h2M12 14h2M16 14h2' },
  { key: 'expenses', path: '/expenses', icon: 'M12 3v18M16 7c-1-1.5-3-2-4-2-2 0-4 1-4 3s2 2.5 4 3 4 1 4 3-2 3-4 3c-1.5 0-3-.5-4-2' },
  { key: 'polls', path: '/polls', icon: 'M5 20V10M12 20V4M19 20v-7' },
  { key: 'lists', path: '/lists', icon: 'M9 6h11M9 12h11M9 18h11M4 6l1 1 2-2M4 12l1 1 2-2M4 18l1 1 2-2' },
  { key: 'quotes', path: '/quotes', icon: 'M7 8h4v5H6c0 2 1 3 3 3M15 8h4v5h-5c0 2 1 3 3 3' },
  { key: 'trips', path: '/trips', icon: 'M3 12l18-8-6 17-3-7z' },
  { key: 'games', path: '/games', icon: 'M6 9h12a3 3 0 013 3v3a3 3 0 01-5 2l-1-2H9l-1 2a3 3 0 01-5-2v-3a3 3 0 013-3zM8 11v4M6 13h4' },
  { key: 'wrapped', path: '/wrapped', icon: 'M12 3l2.5 6 6.5.5-5 4.3 1.6 6.4L12 16.5 6.4 20.2 8 13.8 3 9.5 9.5 9z' },
  { key: 'profile', path: '/profile', icon: 'M12 12a4 4 0 100-8 4 4 0 000 8zM4 21c0-4 4-6 8-6s8 2 8 6' },
] as const

export const primaryMobileKeys = ['home', 'spaces', 'events', 'memories'] as const

export function sectionByKey(key: string): NavItem | undefined {
  return navItems.find((item) => item.key === key)
}
