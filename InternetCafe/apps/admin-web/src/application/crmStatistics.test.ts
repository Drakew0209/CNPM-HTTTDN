import { describe, expect, it } from 'vitest';
import { ageDistribution, surveyResults } from './crmStatistics';

describe('CRM statistics', () => {
  it('uses completed birthdays at age boundaries and includes missing/invalid dates in the denominator', () => {
    const distribution = ageDistribution([
      { id: 'a', dateOfBirth: '2008-11-12' }, { id: 'b', dateOfBirth: '2008-11-11' },
      { id: 'c', dateOfBirth: '2001-11-11' }, { id: 'd', dateOfBirth: '1991-11-11' },
      { id: 'e' }, { id: 'f', dateOfBirth: '2027-01-01' }, { id: 'g', dateOfBirth: '2000-02-30' },
      { id: 'h', dateOfBirth: '2000-02-29' },
    ], new Date(2026, 10, 11));
    expect(distribution.map(row => row.count)).toEqual([1, 1, 2, 1, 3]);
    expect(distribution.reduce((sum, row) => sum + row.percent, 0)).toBe(100);
    expect(ageDistribution([]).every(row => row.percent === 0 && row.count === 0)).toBe(true);
  });

  it('counts answers separately per question, retains zero choices and uses each question’s valid responses', () => {
    const rows = surveyResults({ id: 's', questions: [
      { id: 'q1', text: 'Question 1', options: ['A', 'B', 'C'] },
      { id: 'q2', text: 'Question 2', options: ['A', 'B'] },
    ], responses: [
      { customerId: 'c1', answers: { q1: 'A', q2: 'B' } },
      { customerId: 'c2', answers: { q1: 'A' } },
      { customerId: 'c3', answers: { q1: 'B', q2: 'old answer' } },
    ] });
    expect(rows.map(row => row.count)).toEqual([2, 1, 0, 0, 1]);
    expect(rows[0].percent).toBeCloseTo(200 / 3);
    expect(rows[4].percent).toBe(100);
    expect(surveyResults()).toEqual([]);
    expect(surveyResults({ id: 's', questions: [{ id: 'q', text: 'Q', options: ['A', 'B'] }], responses: [] }).every(row => row.percent === 0)).toBe(true);
  });
});
