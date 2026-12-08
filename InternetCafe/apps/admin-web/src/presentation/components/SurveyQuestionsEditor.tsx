import { Button, Card, Divider, Form, Input } from 'antd';
import { DeleteOutlined, PlusOutlined } from '@ant-design/icons';

export function SurveyQuestionsEditor() {
  return <Form.List name="questions" rules={[{ validator: async (_, questions) => {
    if (!questions?.length) throw new Error('Cần ít nhất một câu hỏi.');
  } }]}>
    {(questions, { add, remove }, { errors }) => <>
      <Divider>Câu hỏi khảo sát</Divider>
      {questions.map(({ key, name, ...rest }) => <Card key={key} size="small" className="question-card">
        <Form.Item {...rest} name={[name, 'id']} hidden><Input /></Form.Item>
        <Form.Item {...rest} name={[name, 'text']} label={`Câu ${name + 1}`} rules={[{ required: true, whitespace: true, message: 'Nhập câu hỏi.' }]}>
          <Input aria-label={`Câu hỏi ${name + 1}`} />
        </Form.Item>
        <div className="survey-options-label">Đáp án <span className="muted">· Chọn một đáp án khi trả lời</span></div>
        <Form.List name={[name, 'options']} rules={[{ validator: async (_, values: string[] | undefined) => {
          const options = (values ?? []).map(value => (value ?? '').trim());
          if (options.length < 2) throw new Error('Cần ít nhất hai đáp án.');
          if (options.some(value => !value)) throw new Error('Vui lòng nhập nội dung cho từng đáp án.');
          if (new Set(options).size !== options.length) throw new Error('Các đáp án phải khác nhau.');
        } }]}>
          {(options, { add: addOption, remove: removeOption }, { errors: optionErrors }) => <>
            {options.map(({ key: optionKey, name: optionName, ...optionRest }) => <div className="survey-option-editor" key={optionKey}>
              <span aria-hidden="true" className="survey-option-marker">○</span>
              <Form.Item {...optionRest} name={optionName} rules={[
                { required: true, whitespace: true, message: 'Nhập nội dung đáp án.' },
                { pattern: /^[^|\r\n]*$/, message: 'Đáp án không được chứa dấu | hoặc xuống dòng.' },
              ]}>
                <Input aria-label={`Câu ${name + 1} - Đáp án ${optionName + 1}`} placeholder={`Lựa chọn ${optionName + 1}`} />
              </Form.Item>
              <Button type="text" danger icon={<DeleteOutlined />} aria-label={`Xóa đáp án ${optionName + 1} của câu ${name + 1}`} disabled={options.length === 1} onClick={() => removeOption(optionName)} />
            </div>)}
            <Form.ErrorList errors={optionErrors} />
            <Button type="dashed" aria-label={`Thêm đáp án cho câu ${name + 1}`} icon={<PlusOutlined />} onClick={() => addOption('')} className="survey-add-option">Thêm đáp án</Button>
          </>}
        </Form.List>
        <Button danger onClick={() => remove(name)}>Xóa câu hỏi</Button>
      </Card>)}
      <Form.ErrorList errors={errors} />
      <Button icon={<PlusOutlined />} onClick={() => add({ text: '', options: [''] })}>Thêm câu hỏi</Button>
    </>}
  </Form.List>;
}
