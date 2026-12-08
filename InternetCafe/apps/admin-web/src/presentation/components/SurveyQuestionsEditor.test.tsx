// @vitest-environment jsdom
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { Button, Form } from 'antd';
import { SurveyQuestionsEditor } from './SurveyQuestionsEditor';

beforeAll(() => {
  window.matchMedia = vi.fn().mockImplementation(query => ({ matches: false, media: query, addListener() {}, removeListener() {}, addEventListener() {}, removeEventListener() {}, dispatchEvent() { return false; } }));
});
afterEach(cleanup);

function editor(onFinish: (values: unknown) => void, options = ['']) {
  return render(<Form initialValues={{ questions: [{ id: 'q-123', text: 'Bạn đánh giá thế nào?', options }] }} onFinish={onFinish}>
    <SurveyQuestionsEditor /><Button htmlType="submit">Lưu khảo sát</Button>
  </Form>);
}

describe('survey answer editor', () => {
  it('adds and removes individual choices and submits the existing array API format', async () => {
    const saved = vi.fn(); editor(saved);
    expect(screen.getAllByPlaceholderText(/Lựa chọn/)).toHaveLength(1);
    fireEvent.change(screen.getByLabelText('Câu 1 - Đáp án 1'), { target: { value: 'Rất hài lòng' } });
    fireEvent.click(screen.getByRole('button', { name: 'Thêm đáp án cho câu 1' }));
    fireEvent.change(screen.getByLabelText('Câu 1 - Đáp án 2'), { target: { value: 'Hài lòng' } });
    fireEvent.click(screen.getByRole('button', { name: 'Thêm đáp án cho câu 1' }));
    fireEvent.change(screen.getByLabelText('Câu 1 - Đáp án 3'), { target: { value: 'Cần cải thiện' } });
    fireEvent.click(screen.getByRole('button', { name: 'Xóa đáp án 2 của câu 1' }));
    fireEvent.click(screen.getByRole('button', { name: 'Lưu khảo sát' }));
    await waitFor(() => expect(saved).toHaveBeenCalledTimes(1));
    expect(saved.mock.calls[0][0].questions).toEqual([{ id: 'q-123', text: 'Bạn đánh giá thế nào?', options: ['Rất hài lòng', 'Cần cải thiện'] }]);
  });

  it('blocks one choice, empty choices and duplicates, and keeps existing draft choices editable', async () => {
    const saved = vi.fn(); editor(saved, ['Có']);
    fireEvent.click(screen.getByRole('button', { name: 'Lưu khảo sát' }));
    await screen.findByText('Cần ít nhất hai đáp án.');
    expect(saved).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Thêm đáp án cho câu 1' }));
    fireEvent.click(screen.getByRole('button', { name: 'Lưu khảo sát' }));
    await screen.findByText('Nhập nội dung đáp án.');
    expect(saved).not.toHaveBeenCalled();
    fireEvent.change(screen.getByLabelText('Câu 1 - Đáp án 2'), { target: { value: ' Có ' } });
    fireEvent.click(screen.getByRole('button', { name: 'Lưu khảo sát' }));
    await screen.findByText('Các đáp án phải khác nhau.');
    expect(saved).not.toHaveBeenCalled();
    fireEvent.change(screen.getByLabelText('Câu 1 - Đáp án 2'), { target: { value: 'Không' } });
    fireEvent.click(screen.getByRole('button', { name: 'Lưu khảo sát' }));
    await waitFor(() => expect(saved).toHaveBeenCalledTimes(1));
  });
});
