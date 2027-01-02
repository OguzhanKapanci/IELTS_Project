(() => {
    const questions = [
        {
            skill: 'Reading',
            example: 'The museum opened to the public in 1985.',
            prompt: '“Construction began in 1980.” Metne göre bu ifade nasıl değerlendirilir?',
            options: ['True', 'False', 'Not Given'],
            answer: 2,
            why: 'Metin açılış yılını veriyor. İnşaatın ne zaman başladığını ne doğruluyor ne de çürütüyor.'
        },
        {
            skill: 'Listening · konuşma dökümü',
            example: '“We’ll meet at platform thirteen. Sorry, I’ve just checked. It’s platform thirty.”',
            prompt: 'Buluşma yeri için hangi peron numarasını yazarsın?',
            options: ['13', '30', '33'],
            answer: 1,
            why: 'Konuşmacı ilk söylediği sayıyı düzeltiyor. “Sorry” sözcüğünden sonra gelen “thirty” doğru bilgi.'
        },
        {
            skill: 'Writing · Task 1',
            example: 'Bicycle trips per day: 2010 — 200 | 2015 — 350 | 2020 — 600',
            prompt: 'Hangi cümle veriyi kişisel yorum katmadan özetliyor?',
            options: ['Daily bicycle trips tripled between 2010 and 2020.', 'People cycled more because fuel was expensive.', 'The city should build more cycle lanes.'],
            answer: 0,
            why: 'Günlük yolculuk sayısı 200’den 600’e çıkarak üç katına ulaşıyor. Veride artışın nedeni veya bir öneri yer almıyor.'
        }
    ];

    const quiz = document.querySelector('.g-quiz');
    const content = quiz.querySelector('#quiz-content');
    const next = quiz.querySelector('#quiz-next');
    const score = quiz.querySelector('#quiz-score');
    let index = 0;
    let correct = 0;
    function showQuestion() {
        const q = questions[index];
        quiz.querySelector('#quiz-step').textContent = (index + 1) + ' / ' + questions.length + ' · ' + q.skill;
        score.textContent = correct + ' doğru';
        next.hidden = true;
        const example = document.createElement('blockquote');
        example.lang = 'en';
        example.textContent = q.example;
        const prompt = document.createElement('p');
        prompt.textContent = q.prompt;
        const choices = document.createElement('div');
        const feedback = document.createElement('p');
        feedback.className = 'g-feedback';
        content.replaceChildren(example, prompt, choices, feedback);
        q.options.forEach((option, i) => {
            const button = document.createElement('button');
            button.type = 'button';
            button.lang = 'en';
            button.textContent = option;
            choices.append(button);
            button.addEventListener('click', () => {
                const right = i === q.answer;
                if (right) correct++;
                for (const item of choices.children) item.disabled = true;
                choices.children[q.answer].classList.add('g-right');
                if (!right) button.classList.add('g-wrong');
                score.textContent = correct + ' doğru';
                feedback.textContent = (right ? 'Doğru! ' : 'Doğru cevap “' + q.options[q.answer] + '”. ') + q.why;
                next.textContent = index === questions.length - 1 ? 'Tekrar dene' : 'Sonraki soru →';
                next.hidden = false;
            });
        });
    }

    next.addEventListener('click', () => {
        index = (index + 1) % questions.length;
        if (index === 0) correct = 0;
        showQuestion();
        content.querySelector('button').focus();
    });
    showQuestion();
    quiz.hidden = false;

    const calc = document.querySelector('.g-calc');
    const fields = [...calc.querySelectorAll('select')];
    function update() {
        const total = fields.reduce((sum, field) => sum + Number(field.value), 0);
        const average = total / fields.length;
        calc.querySelector('strong').textContent = (Math.round(average * 2) / 2).toFixed(1);
        calc.querySelector('small').textContent = total + ' ÷ 4 = ' + average;
    }
    calc.addEventListener('change', update);
    update();
    calc.hidden = false;

    const links = [...document.querySelectorAll('.g-toc a')];
    const sections = links.map(link => document.querySelector(link.hash));
    function highlight() {
        const atEnd = window.scrollY + window.innerHeight >= document.documentElement.scrollHeight - 2;
        const current = atEnd ? sections.length - 1 :
            Math.max(0, sections.findLastIndex(section => section.getBoundingClientRect().top <= window.innerHeight * .35));
        links.forEach((link, i) => link.classList.toggle('is-current', i === current));
    }
    window.addEventListener('scroll', highlight, { passive: true });
    highlight();
})();
