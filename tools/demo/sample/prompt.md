## What is wanted

In the checkout, when the payment fails, I want an error message that says nothing was charged.
I want a button there to try again.

## Context

When the payment fails, we show a blank page.
People think their money is gone.
The webhook works.

## Constraints

- The cart has to stay.
- Don't touch the webhook.

## Open questions

- How often may somebody try again? I'm not sure yet.
- What should happen when somebody has used up their tries, if there is a limit?
- Is it certain that nothing was charged in every case where the payment fails?
- What is the exact wording of the error message?
- Does the button submit the same payment again, or lead back to the payment step?
