(() => {
    const row = document.getElementById('invoicePaymentRow');
    const form = document.getElementById('invoicePaymentForm');
    const amount = form.elements.namedItem('Odeme.Tutar');
    const submit = form.querySelector('button[type=submit]');
    const error = document.getElementById('invoicePaymentError');
    const toggles = [...document.querySelectorAll('.invoice-pay-toggle')];
    const menus = [...document.querySelectorAll('.invoice-row-menu')];
    let selected = null;

    function closePayment(restoreFocus) {
        row.hidden = true;
        selected?.setAttribute('aria-expanded', 'false');
        if (restoreFocus) selected?.focus();
        selected = null;
    }

    function openPayment(button, preserveValues) {
        closePayment(false);
        selected = button;
        button.closest('tr').after(row);
        button.setAttribute('aria-expanded', 'true');
        for (const value of form.querySelectorAll('[data-payment-value]')) {
            value.textContent = button.dataset[value.dataset.paymentValue];
        }
        amount.max = button.dataset.amount;
        if (!preserveValues) {
            form.elements.namedItem('Odeme.FaturaId').value = button.dataset.id;
            form.elements.namedItem('Odeme.IstekId').value = button.dataset.request;
            form.elements.namedItem('Odeme.Tarih').value = row.dataset.date;
            form.elements.namedItem('Odeme.KasaHesapId').selectedIndex = 0;
            amount.value = button.dataset.amount;
            if (error) error.hidden = true;
        }
        row.hidden = false;
        amount.focus({ preventScroll: true });
        row.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    }

    for (const button of toggles) {
        button.addEventListener('click', () => {
            if (selected === button) closePayment(true);
            else openPayment(button, false);
        });
    }

    document.getElementById('cancelInvoicePayment').addEventListener('click', () => closePayment(true));
    form.addEventListener('submit', event => {
        if (submit.disabled) event.preventDefault();
        else submit.disabled = true;
    });
    window.addEventListener('pageshow', () => { submit.disabled = false; });

    document.addEventListener('click', event => {
        for (const menu of menus) {
            if (menu.open && !menu.contains(event.target)) menu.open = false;
        }
    });
    document.addEventListener('keydown', event => {
        if (event.key !== 'Escape') return;
        const menu = event.target.closest('.invoice-row-menu[open]');
        if (menu) {
            menu.open = false;
            menu.querySelector('summary').focus();
        } else if (selected && (form.contains(event.target) || event.target === selected)) {
            closePayment(true);
        }
    });
    const reopen = toggles.find(button => button.dataset.id === row.dataset.reopen);
    if (reopen) openPayment(reopen, true);
})();
