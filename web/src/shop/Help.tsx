import { language, t } from '../i18n';
import { useSite } from '../ui';
import { useShop } from './till';

const HOME = 'https://github.com/phcaradanai/payment-settlement-engine';
const guide = () => `${HOME}/blob/main/docs/shop/README${language() === 'th' ? '.th' : ''}.md`;
const Out = ({ to, children }: { to: string; children: string }) => <a href={to} target="_blank" rel="noreferrer">{children}</a>;

/** The way from this trial to a shop with real money. */
export function ForReal() {
  return (
    <div className="real">
      <p>{t('Here all money is made up. On your own computer the same program takes real cash, and real PromptPay transfers that go to your own bank account. It costs nothing.')}</p>
      <ol>
        <li><strong>{t('Install Docker Desktop')}</strong> <span>{t('The free program that this one runs in.')}</span> <Out to="https://docs.docker.com/get-started/get-docker/">{t('Get Docker Desktop')}</Out></li>
        <li><strong>{t('Download this program and unpack it')}</strong> <Out to={`${HOME}/archive/refs/heads/main.zip`}>{t('Download the ZIP file')}</Out></li>
        <li><strong>{t('Double-click open-shop.cmd')}</strong> <span>{t('On a Mac it is open-shop.command. The first time takes 5 to 15 minutes.')}</span></li>
        <li><strong>{t('Answer three questions and sell')}</strong> <span>{t('The shop opens in the browser by itself.')}</span></li>
      </ol>
      <p><Out to={guide()}>{t('The whole guide, with every step')}</Out></p>
    </div>
  );
}

export function Help() {
  const { sandbox } = useSite();
  const { shop } = useShop();
  const local = ['localhost', '127.0.0.1'].includes(location.hostname) && !sandbox;
  const questions: [string, string][] = [
    [t('How do I sell something?'), t('Press Sell, then the pictures of what the customer wants, then how they pay. With cash, enter what you were given and the change appears.')],
    [t('How do I know that a transfer has arrived?'), t('Look into the app of your bank. This program cannot see your bank account. Press "The money has arrived" only after you have seen it there.')],
    [t('A customer wants money back'), t('Open Receipts, press the sale, then "Give money back". Cash and transfers you return yourself, and this program notes it down.')],
    [t('How do I print a receipt?'), t('Open the receipt and press Print. Any printer that this computer knows will do, also a small one for 80 mm paper.')],
    [t('Somebody ordered and pays later'), t('Fill the basket, then press "Keep for later" and give it a name, such as Table 4. It waits on this computer until you press it again. If they order more, add it and keep the bill again: the name stays.')],
    ...(sandbox ? [] : [
      [t('Where is my data?'), local ? t('On this computer. A backup is written every day into the folder shop-files, under backups. Copy it to a USB stick now and then.') : t('On the server where this program runs. Whoever runs it can tell you about its backups.')],
      ...(local ? [[t('Can I use my phone, or a second till?'), t('This installation answers only on this computer. To reach it from elsewhere, it has to run on a server with an address of its own. The guide shows how.')]] : []),
      ...(shop.cards ? [] : [[t('Can I take cards?'), t('Not yet. That needs a contract with a payment company or a bank, and somebody who connects this program to it. The guide says what to prepare.')]]),
    ] as [string, string][]),
  ];
  return (
    <>
      {sandbox && <section><h2>{t('Use it for my own shop')}</h2><ForReal /></section>}
      <section className="questions"><h2>{t('Questions')}</h2>{questions.map(([q, a]) => <details key={q}><summary>{q}</summary><p>{a}</p></details>)}</section>
      {!sandbox && <p><Out to={guide()}>{t('The whole guide, with every step')}</Out></p>}
    </>
  );
}
