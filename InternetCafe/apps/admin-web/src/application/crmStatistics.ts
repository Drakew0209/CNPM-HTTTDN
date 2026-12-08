import type { Row } from './domain';

export function ageDistribution(customers: Row[], today = new Date()) {
  const groups = ['Dưới 18', '18–24', '25–34', '35+', 'Chưa xác định'];
  const counts = new Map(groups.map(group => [group, 0]));
  for (const customer of customers) {
    const raw = String(customer.dateOfBirth ?? '').slice(0, 10);
    const [year, month, day] = raw.split('-').map(Number);
    const birth = new Date(year, month - 1, day);
    const age = today.getFullYear() - year - (today.getMonth() + 1 < month || (today.getMonth() + 1 === month && today.getDate() < day) ? 1 : 0);
    const valid = /^\d{4}-\d{2}-\d{2}$/.test(raw) && birth.getFullYear() === year && birth.getMonth() === month - 1 && birth.getDate() === day && age >= 0 && age <= 120;
    const group = !valid ? groups[4] : age < 18 ? groups[0] : age < 25 ? groups[1] : age < 35 ? groups[2] : groups[3];
    counts.set(group, counts.get(group)! + 1);
  }
  return groups.map(group => ({ id: group, group, count: counts.get(group)!, percent: customers.length ? counts.get(group)! * 100 / customers.length : 0 }));
}

type Question = { id: string; text: string; options: string[] };
type Response = { customerId: string; answers: Record<string, string> };
export function surveyResults(survey?: Row) {
  const questions: Question[] = Array.isArray(survey?.questions) ? survey.questions : [];
  const responses: Response[] = Array.isArray(survey?.responses) ? survey.responses : [];
  return questions.flatMap(question => {
    const answered = responses.filter(response => question.options.includes(response.answers[question.id])).length;
    return question.options.map((option, index) => {
      const count = responses.filter(response => response.answers[question.id] === option).length;
      return { id: `${question.id}-${index}`, question: question.text, option, count, answered, percent: answered ? count * 100 / answered : 0 };
    });
  });
}
