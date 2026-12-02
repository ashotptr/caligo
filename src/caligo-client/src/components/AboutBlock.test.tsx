import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import AboutBlock from './AboutBlock';

const info = {
  summary: 'Band is a group from the coast.',
  sourceName: 'Wikipedia',
  sourceUrl: 'https://en.wikipedia.org/wiki/Band_(group)',
  news: [
    { title: 'Band announces a new tour', link: 'https://news.example.test/1', source: 'news.example.test', publishedAt: '2026-12-01T10:00:00+00:00' },
    { title: 'A link that is not a web page', link: 'javascript:alert(1)', source: 'bad.example.test', publishedAt: null }
  ]
};

describe('AboutBlock', () => {
  it('shows the summary with its source, and only news that links to web pages', () => {
    render(<AboutBlock info={info} showSummary />);

    expect(screen.getByText('Band is a group from the coast.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Wikipedia' })).toHaveAttribute('href', 'https://en.wikipedia.org/wiki/Band_(group)');
    expect(screen.getByRole('link', { name: 'Band announces a new tour' })).toHaveAttribute('href', 'https://news.example.test/1');
    expect(screen.queryByText('A link that is not a web page')).not.toBeInTheDocument();
  });

  it('leaves the summary out when the page already has its own, and shows nothing without details', () => {
    const { container, rerender } = render(<AboutBlock info={{ ...info, news: [] }} showSummary={false} />);

    expect(screen.queryByText('About')).not.toBeInTheDocument();

    rerender(<AboutBlock info={undefined} showSummary />);

    expect(container).toBeEmptyDOMElement();
  });
});
