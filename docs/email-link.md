# Email link

Place an Email link inside a form to open the visitor's mail application with a draft. Configure **To**, **CC**, **BCC**, **Subject** and **Body**. A placeholder such as `{email}` or `{reference}` uses the form field with that key. The link updates as the visitor edits the form.

For a case form, set **To** to `{requesterEmail}` and **Subject** to `[{reference}] Your request`. In a multiline body, a line whose placeholders are all empty is omitted. **Link text** can use the same placeholders and defaults to the resolved recipients. **Empty text** appears when **To** resolves to an empty value.
