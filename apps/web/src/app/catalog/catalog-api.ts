import { HttpClient, HttpParams } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';

export interface Movie {
  id: string;
  title: string;
  overview: string;
  releaseYear: number | null;
  posterPath: string | null;
  backdropPath: string | null;
}

export interface Genre {
  slug: string;
  name: string;
}

export interface Country {
  code: string;
  name: string;
}

export interface CatalogFilters {
  genres: Genre[];
  countries: Country[];
  years: number[];
}

export interface MovieFilters {
  genre: string | null;
  type: string | null;
  country: string | null;
  year: string | null;
}

export type MovieCard = Pick<Movie, 'id' | 'title' | 'releaseYear' | 'posterPath'>;

export interface CatalogHome {
  genres: Genre[];
  rows: { slug: string; title: string; movies: Movie[] }[];
}

export interface MoviePage {
  items: MovieCard[];
  nextCursor: string | null;
}

export interface MovieDetails {
  movie: Movie;
  genres: Genre[];
  attribution: string;
  trailerUrl: string | null;
  sourceUrl: string | null;
  contentType: 'movie' | 'series';
  countries: Country[];
}

@Injectable({ providedIn: 'root' })
export class CatalogApi {
  private readonly http = inject(HttpClient);

  home() {
    return this.http.get<CatalogHome>('/api/catalog/home');
  }

  filters() {
    return this.http.get<CatalogFilters>('/api/catalog/filters');
  }

  movies(filters: MovieFilters, after: string | null) {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(filters)) {
      if (value) params = params.set(key, value);
    }
    if (after) params = params.set('after', after);
    return this.http.get<MoviePage>('/api/catalog/movies', { params });
  }

  movie(id: string) {
    return this.http.get<MovieDetails>(`/api/catalog/movies/${encodeURIComponent(id)}`);
  }
}
