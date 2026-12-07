import type { ExpenseAuthor } from './expenses'
import { isDateKey, safeHttpsUrl } from './lists'

export const restaurantStatuses = ['Wishlist', 'Visited'] as const
export type RestaurantStatus = (typeof restaurantStatuses)[number]

export const maxRestaurantName = 100
export const maxRestaurantCuisine = 40
export const maxRestaurantCity = 60
export const maxRestaurantNotes = 500
export const maxRestaurants = 200
export const minRestaurantSearch = 2
export const priceLevels = [1, 2, 3, 4] as const
export const ratings = [1, 2, 3, 4, 5] as const

export interface Restaurant {
  id: string
  spaceId: string
  tripId: string | null
  name: string
  cuisine: string | null
  city: string | null
  url: string | null
  notes: string | null
  priceLevel: number | null
  status: RestaurantStatus
  visitedOn: string | null
  rating: number | null
  favoriteCount: number
  favoritedByMe: boolean
  createdBy: ExpenseAuthor
  createdAt: string
}

export interface RestaurantFilters {
  status: RestaurantStatus
  search: string
  city: string
  favorites: boolean
}

export function defaultRestaurantFilters(): RestaurantFilters {
  return { status: 'Wishlist', search: '', city: '', favorites: false }
}

/** Search needs two characters; shorter input is ignored rather than sent. */
export function effectiveRestaurantSearch(value: string): string {
  const trimmed = value.trim()
  return Array.from(trimmed).length >= minRestaurantSearch ? trimmed : ''
}

export function restaurantQuery(filters: RestaurantFilters, cursor: string | null = null, limit = 20): string {
  const params = new URLSearchParams({ status: filters.status })
  const search = effectiveRestaurantSearch(filters.search)
  if (search) params.set('search', search)
  if (filters.city.trim()) params.set('city', filters.city.trim())
  if (filters.favorites) params.set('favorites', 'true')
  if (cursor) params.set('cursor', cursor)
  params.set('limit', String(limit))
  return params.toString()
}

export function hasRestaurantFilters(filters: RestaurantFilters): boolean {
  return !!effectiveRestaurantSearch(filters.search) || !!filters.city.trim() || filters.favorites
}

/** "€€€" style price text; the number is read out by the caller's label. */
export function priceText(level: number | null, symbol = '€'): string {
  if (!level || level < 1 || level > 4) return ''
  return symbol.repeat(Math.round(level))
}

export function ratingText(rating: number | null): string {
  return rating ? `${'★'.repeat(rating)}${'☆'.repeat(5 - rating)}` : ''
}

export function applyRestaurantFavorite(restaurant: Restaurant, favorited: boolean): Restaurant {
  if (restaurant.favoritedByMe === favorited) return restaurant
  return { ...restaurant, favoritedByMe: favorited, favoriteCount: Math.max(0, restaurant.favoriteCount + (favorited ? 1 : -1)) }
}

export function sortRestaurants(items: readonly Restaurant[]): Restaurant[] {
  return [...items].sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }) || a.id.localeCompare(b.id))
}

/* ---------- forms ---------- */

export interface RestaurantFormState {
  name: string
  cuisine: string
  city: string
  url: string
  notes: string
  priceLevel: number | null
}

export type RestaurantFormField = 'name' | 'cuisine' | 'city' | 'url' | 'notes'
export type RestaurantFormErrors = Partial<Record<RestaurantFormField, string>>

const chars = (value: string) => Array.from(value).length

export function emptyRestaurantForm(): RestaurantFormState {
  return { name: '', cuisine: '', city: '', url: '', notes: '', priceLevel: null }
}

export function restaurantToForm(restaurant: Restaurant): RestaurantFormState {
  return {
    name: restaurant.name,
    cuisine: restaurant.cuisine ?? '',
    city: restaurant.city ?? '',
    url: restaurant.url ?? '',
    notes: restaurant.notes ?? '',
    priceLevel: restaurant.priceLevel,
  }
}

export function validateRestaurantForm(form: RestaurantFormState): RestaurantFormErrors {
  const errors: RestaurantFormErrors = {}
  const name = form.name.trim()
  if (!name) errors.name = 'restaurants.form.validation.nameRequired'
  else if (chars(name) > maxRestaurantName) errors.name = 'restaurants.form.validation.nameTooLong'
  if (chars(form.cuisine.trim()) > maxRestaurantCuisine) errors.cuisine = 'restaurants.form.validation.cuisineTooLong'
  if (chars(form.city.trim()) > maxRestaurantCity) errors.city = 'restaurants.form.validation.cityTooLong'
  if (chars(form.notes.trim()) > maxRestaurantNotes) errors.notes = 'restaurants.form.validation.notesTooLong'
  const url = form.url.trim()
  if (url && !safeHttpsUrl(url)) errors.url = 'restaurants.form.validation.urlInvalid'
  return errors
}

export function buildRestaurantBody(form: RestaurantFormState) {
  return {
    name: form.name.trim(),
    cuisine: form.cuisine.trim() || null,
    city: form.city.trim() || null,
    url: form.url.trim() || null,
    notes: form.notes.trim() || null,
    priceLevel: form.priceLevel,
  }
}

export function mapRestaurantServerFields(fields: Record<string, string>): RestaurantFormErrors {
  const mapped: RestaurantFormErrors = {}
  for (const name of ['name', 'cuisine', 'city', 'url', 'notes'] as const) {
    if (fields[name]) mapped[name] = fields[name]
  }
  return mapped
}

export interface VisitedFormState {
  visitedOn: string
  rating: number | null
}

export function validateVisited(form: VisitedFormState, today: string): { visitedOn?: string } {
  if (form.visitedOn && !isDateKey(form.visitedOn)) return { visitedOn: 'restaurants.visited.validation.dateInvalid' }
  if (form.visitedOn && form.visitedOn > today) return { visitedOn: 'restaurants.visited.validation.future' }
  return {}
}

export function buildVisitedBody(form: VisitedFormState, today: string) {
  return { visitedOn: form.visitedOn || today, rating: form.rating }
}

/* ---------- errors ---------- */

const errorKeys: Record<string, string> = {
  limit_reached: 'restaurants.errors.limitReached',
  space_archived: 'trips.errors.spaceArchived',
  module_disabled: 'trips.errors.moduleDisabled',
}

export function restaurantErrorKey(error: { status: number, code?: string }, fallback = 'restaurants.errors.generic'): string {
  if (error.code && errorKeys[error.code]) return errorKeys[error.code]!
  if (error.status === 403) return 'trips.errors.forbidden'
  if (error.status === 404) return 'trips.errors.notFound'
  return fallback
}
