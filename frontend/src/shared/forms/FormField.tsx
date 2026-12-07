import { Form } from 'antd';
import type { ReactNode } from 'react';
import {
  Controller,
  type Control,
  type ControllerRenderProps,
  type FieldPath,
  type FieldValues,
  type RegisterOptions,
} from 'react-hook-form';

/**
 * One React Hook Form field laid out as an Ant Design form item: label linked to the input (`id`),
 * required marker, and the field's error (client rule or server validation) shown below it.
 */
export function FormField<T extends FieldValues, N extends FieldPath<T>>({
  control,
  name,
  id,
  label,
  rules,
  extra,
  children,
}: {
  control: Control<T>;
  name: N;
  id: string;
  label: ReactNode;
  rules?: Omit<RegisterOptions<T, N>, 'valueAsNumber' | 'valueAsDate' | 'setValueAs' | 'disabled'>;
  extra?: ReactNode;
  children: (field: ControllerRenderProps<T, N> & { id: string; status: 'error' | undefined }) => ReactNode;
}) {
  return (
    <Controller
      control={control}
      name={name}
      {...(rules === undefined ? {} : { rules })}
      render={({ field, fieldState }) => (
        <Form.Item
          label={label}
          htmlFor={id}
          required={rules?.required !== undefined}
          validateStatus={fieldState.error === undefined ? undefined : 'error'}
          help={fieldState.error?.message}
          extra={extra}
        >
          {children({ ...field, id, status: fieldState.error === undefined ? undefined : 'error' })}
        </Form.Item>
      )}
    />
  );
}
